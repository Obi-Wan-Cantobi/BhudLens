using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Blish_HUD;
using BhudLens.Interop;
using BhudLens.Ipc;
using Microsoft.Xna.Framework;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using D3D11Texture2D = SharpDX.Direct3D11.Texture2D;
using Device = SharpDX.Direct3D11.Device;
using GraphicsDevice = Microsoft.Xna.Framework.Graphics.GraphicsDevice;

namespace BhudLens.Capture {

    // Fills the world layer's depth buffer with the game's scene depth, published by the addon,
    // so Blish HUD's own depth testing hides world entities behind terrain.
    internal sealed unsafe class DepthSeeder : IDisposable {

        private static readonly Logger Logger = Logger.GetLogger<DepthSeeder>();

        private const string SHADER_RESOURCE = "BhudLens.Shaders.DepthSeed.hlsl";

        private const float RELATIVE_BIAS   = 0.002f;
        private const float MIN_INCIDENCE   = 0.2f;

        [StructLayout(LayoutKind.Sequential)]
        private struct SeedConstants {
            public Vector4 BlishRight;
            public Vector4 BlishUp;
            public Vector4 BlishFront;
            public Vector4 BlishParams;

            public Vector4 DepthRight;
            public Vector4 DepthUp;
            public Vector4 DepthFront;
            public Vector4 DepthParams;

            public Vector4 DepthOffset;
            public Vector4 Bias;
            public Vector4 DepthUv;
        }

        private sealed class DepthSlot : IDisposable {

            public ulong              Handle;
            public D3D11Texture2D     Texture;
            public KeyedMutex         Mutex;
            public ShaderResourceView View;

            public void Dispose() {
                this.View?.Dispose();
                this.Mutex?.Dispose();
                this.Texture?.Dispose();

                this.View    = null;
                this.Mutex   = null;
                this.Texture = null;
                this.Handle  = 0;
            }

        }

        private static readonly CompiledShader VertexCode = new CompiledShader(SHADER_RESOURCE, "VSMain",  "vs_5_0");
        private static readonly CompiledShader SeedCode   = new CompiledShader(SHADER_RESOURCE, "PSMain",  "ps_5_0");
        private static readonly CompiledShader DebugCode  = new CompiledShader(SHADER_RESOURCE, "PSDebug", "ps_5_0");

        // The debug shader only compiles once the debug overlay is first used.
        public static void Precompile() {
            VertexCode.Start();
            SeedCode.Start();
        }

        private readonly SharedBlock _block;
        private readonly DepthSlot[] _slots = { new DepthSlot(), new DepthSlot(), new DepthSlot() };

        private Device            _device;
        private VertexShader      _vertexShader;
        private PixelShader       _seedShader;
        private PixelShader       _debugShader;
        private BlendState        _debugBlendState;
        private DepthStencilState _debugDepthState;
        private BlendState        _blendState;
        private DepthStencilState _depthState;
        private RasterizerState   _rasterizerState;
        private SamplerState      _samplerState;
        private Buffer            _constants;

        private bool _failed;

        public DepthSeeder(SharedBlock block) {
            _block = block;
        }

        public bool Seed(GraphicsDevice graphicsDevice, MumbleCamera blishCamera, float nearPlane, float farPlane, float tolerance, bool visualize) {
            if (_failed) return false;

            var layer = _block.GetLayer(IpcConstants.LAYER_DEPTH);
            if (Volatile.Read(ref layer->Valid) == 0) return false;

            try {
                var device  = BlishInternals.GetDevice(graphicsDevice);
                var context = BlishInternals.GetContext(graphicsDevice);

                if (!EnsureResources(device)) return false;

                if (visualize && _debugShader == null) {
                    byte[] debugBytecode = DebugCode.TryGetBytecode();
                    if (debugBytecode != null) {
                        _debugShader = new PixelShader(device, debugBytecode);
                    }
                }

                int index = AcquireLatest(layer);
                if (index < 0) return false;

                try {
                    float* fields      = SharedBlock.GetCamera(layer, index);
                    var    depthCamera = MumbleCamera.Read(fields);
                    float  zFar        = fields[IpcConstants.CAMERA_Z_FAR];

                    if (depthCamera.FieldOfView <= 0 || zFar <= 0) return false;

                    float textureWidth  = Volatile.Read(ref layer->Width);
                    float textureHeight = Volatile.Read(ref layer->Height);
                    float sceneWidth    = fields[IpcConstants.CAMERA_VIEWPORT];
                    float sceneHeight   = fields[IpcConstants.CAMERA_VIEWPORT + 1];

                    if (sceneWidth  <= 0 || sceneWidth  > textureWidth)  sceneWidth  = textureWidth;
                    if (sceneHeight <= 0 || sceneHeight > textureHeight) sceneHeight = textureHeight;

                    var constants = new SeedConstants() {
                        BlishRight  = new Vector4(blishCamera.Right, 0),
                        BlishUp     = new Vector4(blishCamera.Up,    0),
                        BlishFront  = new Vector4(blishCamera.Front, 0),
                        BlishParams = new Vector4(blishCamera.TanHalfWidth, blishCamera.TanHalfHeight, nearPlane, farPlane),
                        DepthRight  = new Vector4(depthCamera.Right, 0),
                        DepthUp     = new Vector4(depthCamera.Up,    0),
                        DepthFront  = new Vector4(depthCamera.Front, 0),
                        DepthParams = new Vector4(depthCamera.TanHalfWidth, depthCamera.TanHalfHeight, zFar, 0),
                        DepthOffset = new Vector4(depthCamera.Position - blishCamera.Position, 0),
                        Bias        = new Vector4(RELATIVE_BIAS, tolerance, MIN_INCIDENCE, 0),
                        DepthUv     = new Vector4(sceneWidth / textureWidth, sceneHeight / textureHeight, 0, 0)
                    };

                    Draw(context, _slots[index].View, ref constants, graphicsDevice.PresentationParameters.BackBufferWidth, graphicsDevice.PresentationParameters.BackBufferHeight, visualize);
                } finally {
                    _slots[index].Mutex.Release(0);
                    _block.SetReading(IpcConstants.LAYER_DEPTH, -1);
                }

                return true;
            } catch (Exception ex) {
                _failed = true;
                Logger.Warn(ex, "Failed to seed the world layer with scene depth. Terrain occlusion is disabled until BhudLens is reloaded.");
                return false;
            }
        }

        private int AcquireLatest(LayerBlock* layer) {
            int latest = Volatile.Read(ref layer->Latest);
            if (latest < 0 || latest >= IpcConstants.RING_SIZE) return -1;

            for (int step = 0; step < IpcConstants.RING_SIZE; step++) {
                int   index  = (latest - step + IpcConstants.RING_SIZE) % IpcConstants.RING_SIZE;
                ulong handle = Volatile.Read(ref layer->Handles[index]);

                if (handle == 0) continue;

                var slot = _slots[index];
                if (slot.Handle != handle) {
                    slot.Dispose();
                    slot.Texture = _device.OpenSharedResource<D3D11Texture2D>(new IntPtr((long)handle));
                    slot.Mutex   = slot.Texture.QueryInterface<KeyedMutex>();
                    slot.View    = new ShaderResourceView(_device, slot.Texture);
                    slot.Handle  = handle;
                }

                _block.SetReading(IpcConstants.LAYER_DEPTH, index);

                if (slot.Mutex.Acquire(0, 0).Code == 0) return index;
            }

            _block.SetReading(IpcConstants.LAYER_DEPTH, -1);
            return -1;
        }

        private void Draw(DeviceContext context, ShaderResourceView depth, ref SeedConstants constants, int width, int height, bool visualize) {
            context.UpdateSubresource(ref constants, _constants);

            using (new D3DStateBackup(context)) {
                context.Rasterizer.SetViewport(0, 0, width, height);
                context.Rasterizer.State = _rasterizerState;
                context.OutputMerger.SetBlendState(_blendState);
                context.OutputMerger.SetDepthStencilState(_depthState);
                context.InputAssembler.InputLayout       = null;
                context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                context.VertexShader.Set(_vertexShader);
                context.GeometryShader.Set(null);
                context.PixelShader.Set(_seedShader);
                context.PixelShader.SetShaderResource(0, depth);
                context.PixelShader.SetSampler(0, _samplerState);
                context.PixelShader.SetConstantBuffer(0, _constants);

                context.Draw(3, 0);

                if (visualize && _debugShader != null) {
                    context.OutputMerger.SetBlendState(_debugBlendState);
                    context.OutputMerger.SetDepthStencilState(_debugDepthState);
                    context.PixelShader.Set(_debugShader);

                    context.Draw(3, 0);
                }

                context.PixelShader.SetShaderResource(0, null);
            }
        }

        private bool EnsureResources(Device device) {
            if (_device == device && _vertexShader != null) return true;

            byte[] vertexBytecode = VertexCode.TryGetBytecode();
            byte[] seedBytecode   = SeedCode.TryGetBytecode();
            if (vertexBytecode == null || seedBytecode == null) return false;

            ReleaseResources();

            _device       = device;
            _vertexShader = new VertexShader(device, vertexBytecode);
            _seedShader   = new PixelShader(device, seedBytecode);

            var debugBlendDesc = BlendStateDescription.Default();
            debugBlendDesc.RenderTarget[0].IsBlendEnabled        = true;
            debugBlendDesc.RenderTarget[0].SourceBlend           = BlendOption.One;
            debugBlendDesc.RenderTarget[0].DestinationBlend      = BlendOption.InverseSourceAlpha;
            debugBlendDesc.RenderTarget[0].BlendOperation        = BlendOperation.Add;
            debugBlendDesc.RenderTarget[0].SourceAlphaBlend      = BlendOption.One;
            debugBlendDesc.RenderTarget[0].DestinationAlphaBlend = BlendOption.InverseSourceAlpha;
            debugBlendDesc.RenderTarget[0].AlphaBlendOperation   = BlendOperation.Add;
            debugBlendDesc.RenderTarget[0].RenderTargetWriteMask = ColorWriteMaskFlags.All;
            _debugBlendState = new BlendState(device, debugBlendDesc);

            var blendDesc = BlendStateDescription.Default();
            blendDesc.RenderTarget[0].IsBlendEnabled        = false;
            blendDesc.RenderTarget[0].RenderTargetWriteMask = 0;
            _blendState = new BlendState(device, blendDesc);

            var stencilOp = new DepthStencilOperationDescription() {
                Comparison         = Comparison.Always,
                PassOperation      = StencilOperation.Keep,
                FailOperation      = StencilOperation.Keep,
                DepthFailOperation = StencilOperation.Keep
            };

            _depthState = new DepthStencilState(device, new DepthStencilStateDescription() {
                IsDepthEnabled   = true,
                DepthWriteMask   = DepthWriteMask.All,
                DepthComparison  = Comparison.Less,
                IsStencilEnabled = false,
                StencilReadMask  = 0xFF,
                StencilWriteMask = 0xFF,
                FrontFace        = stencilOp,
                BackFace         = stencilOp
            });

            _debugDepthState = new DepthStencilState(device, new DepthStencilStateDescription() {
                IsDepthEnabled   = true,
                DepthWriteMask   = DepthWriteMask.Zero,
                DepthComparison  = Comparison.LessEqual,
                IsStencilEnabled = false,
                StencilReadMask  = 0xFF,
                StencilWriteMask = 0xFF,
                FrontFace        = stencilOp,
                BackFace         = stencilOp
            });

            _rasterizerState = new RasterizerState(device, new RasterizerStateDescription() {
                FillMode           = FillMode.Solid,
                CullMode           = CullMode.None,
                IsDepthClipEnabled = true
            });

            _samplerState = new SamplerState(device, new SamplerStateDescription() {
                Filter             = Filter.MinMagMipPoint,
                AddressU           = TextureAddressMode.Clamp,
                AddressV           = TextureAddressMode.Clamp,
                AddressW           = TextureAddressMode.Clamp,
                ComparisonFunction = Comparison.Never,
                MaximumLod         = float.MaxValue
            });

            _constants = new Buffer(device, Marshal.SizeOf<SeedConstants>(), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0);

            return true;
        }

        private void ReleaseResources() {
            foreach (var slot in _slots) {
                slot.Dispose();
            }

            _vertexShader?.Dispose();
            _seedShader?.Dispose();
            _debugShader?.Dispose();
            _debugBlendState?.Dispose();
            _debugDepthState?.Dispose();
            _blendState?.Dispose();
            _depthState?.Dispose();
            _rasterizerState?.Dispose();
            _samplerState?.Dispose();
            _constants?.Dispose();

            _vertexShader    = null;
            _seedShader      = null;
            _debugShader     = null;
            _debugBlendState = null;
            _debugDepthState = null;
            _blendState      = null;
            _depthState      = null;
            _rasterizerState = null;
            _samplerState    = null;
            _constants       = null;
            _device          = null;
        }

        public void Reset() {
            ReleaseResources();
            _failed = false;
        }

        public void Dispose() {
            ReleaseResources();
        }

    }
}
