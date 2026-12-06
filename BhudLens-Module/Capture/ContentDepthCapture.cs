using System;
using System.IO;
using System.Runtime.InteropServices;
using Blish_HUD;
using BhudLens.Interop;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using D3D11Texture2D = SharpDX.Direct3D11.Texture2D;
using Device = SharpDX.Direct3D11.Device;
using GraphicsDevice = Microsoft.Xna.Framework.Graphics.GraphicsDevice;
using RenderTarget2D = Microsoft.Xna.Framework.Graphics.RenderTarget2D;

namespace BhudLens.Capture {

    // Turns the world layer's depth buffer into Blish HUD's view depth, in metres, for the addon's camera correction.
    internal sealed class ContentDepthCapture : IDisposable {

        private static readonly Logger Logger = Logger.GetLogger<ContentDepthCapture>();

        private const string SHADER_RESOURCE = "BhudLens.Shaders.ContentDepth.hlsl";

        [StructLayout(LayoutKind.Sequential)]
        private struct ContentDepthConstants {
            public float NearPlane;
            public float FarPlane;
            public float Padding0;
            public float Padding1;
        }

        private static readonly CompiledShader VertexCode       = new CompiledShader(SHADER_RESOURCE, "VSMain",                "vs_5_0");
        private static readonly CompiledShader MultisampledCode = new CompiledShader(SHADER_RESOURCE, "PSConvertMultisampled", "ps_5_0");
        private static readonly CompiledShader SingleCode       = new CompiledShader(SHADER_RESOURCE, "PSConvertSingle",       "ps_5_0");

        public static void Precompile() {
            VertexCode.Start();
            MultisampledCode.Start();
            SingleCode.Start();
        }

        private Device             _device;
        private VertexShader       _vertexShader;
        private PixelShader        _multisampledShader;
        private PixelShader        _singleShader;
        private RasterizerState    _rasterizerState;
        private DepthStencilState  _depthState;
        private BlendState         _blendState;
        private Buffer             _constants;
        private D3D11Texture2D     _copy;
        private ShaderResourceView _copyView;

        private DepthStencilView     _sourceView;
        private D3D11Texture2D       _source;
        private Texture2DDescription _sourceDesc;

        private bool _failed;

        public bool Capture(GraphicsDevice graphicsDevice, RenderTarget2D target, RenderTargetView output, float nearPlane, float farPlane) {
            if (_failed) return false;

            try {
                var device  = BlishInternals.GetDevice(graphicsDevice);
                var context = BlishInternals.GetContext(graphicsDevice);

                var depthView = BlishInternals.GetDepthView(target);
                if (depthView == null) return false;

                if (!EnsureResources(device)) return false;

                EnsureSource(depthView);

                var  desc         = _sourceDesc;
                bool multisampled = desc.SampleDescription.Count > 1;

                EnsureCopy(desc);
                context.CopyResource(_source, _copy);

                var constants = new ContentDepthConstants() { NearPlane = nearPlane, FarPlane = farPlane };
                context.UpdateSubresource(ref constants, _constants);

                using (new D3DStateBackup(context)) {
                    context.OutputMerger.SetRenderTargets((DepthStencilView)null, output);
                    context.Rasterizer.SetViewport(0, 0, desc.Width, desc.Height);
                    context.Rasterizer.State = _rasterizerState;
                    context.OutputMerger.SetBlendState(_blendState);
                    context.OutputMerger.SetDepthStencilState(_depthState);
                    context.InputAssembler.InputLayout       = null;
                    context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                    context.VertexShader.Set(_vertexShader);
                    context.GeometryShader.Set(null);
                    context.PixelShader.Set(multisampled ? _multisampledShader : _singleShader);
                    context.PixelShader.SetShaderResource(multisampled ? 0 : 1, _copyView);
                    context.PixelShader.SetConstantBuffer(0, _constants);

                    context.Draw(3, 0);

                    context.PixelShader.SetShaderResource(multisampled ? 0 : 1, null);
                }

                return true;
            } catch (Exception ex) {
                _failed = true;
                Logger.Warn(ex, "Failed to capture the world layer's depth. Camera correction falls back to the game's depth until BhudLens is reloaded.");
                return false;
            }
        }

        // The world target's depth view only changes when the target is recreated.
        private void EnsureSource(DepthStencilView depthView) {
            if (ReferenceEquals(depthView, _sourceView) && _source != null) return;

            _source?.Dispose();

            using (var resource = depthView.Resource) {
                _source = resource.QueryInterface<D3D11Texture2D>();
            }

            _sourceView = depthView;
            _sourceDesc = _source.Description;
        }

        private void EnsureCopy(Texture2DDescription depth) {
            if (_copy != null) {
                var existing = _copy.Description;
                if (existing.Width == depth.Width && existing.Height == depth.Height && existing.SampleDescription.Count == depth.SampleDescription.Count) return;
            }

            _copyView?.Dispose();
            _copy?.Dispose();

            bool multisampled = depth.SampleDescription.Count > 1;

            _copy = new D3D11Texture2D(_device, new Texture2DDescription() {
                Width             = depth.Width,
                Height            = depth.Height,
                MipLevels         = 1,
                ArraySize         = 1,
                Format            = Format.R24G8_Typeless,
                SampleDescription = depth.SampleDescription,
                Usage             = ResourceUsage.Default,
                BindFlags         = BindFlags.ShaderResource
            });

            _copyView = new ShaderResourceView(_device, _copy, new ShaderResourceViewDescription() {
                Format    = Format.R24_UNorm_X8_Typeless,
                Dimension = multisampled ? ShaderResourceViewDimension.Texture2DMultisampled : ShaderResourceViewDimension.Texture2D,
                Texture2D = new ShaderResourceViewDescription.Texture2DResource() { MipLevels = 1 }
            });
        }

        private bool EnsureResources(Device device) {
            if (_device == device && _vertexShader != null) return true;

            byte[] vertexBytecode       = VertexCode.TryGetBytecode();
            byte[] multisampledBytecode = MultisampledCode.TryGetBytecode();
            byte[] singleBytecode       = SingleCode.TryGetBytecode();
            if (vertexBytecode == null || multisampledBytecode == null || singleBytecode == null) return false;

            ReleaseResources();

            _device             = device;
            _vertexShader       = new VertexShader(device, vertexBytecode);
            _multisampledShader = new PixelShader(device, multisampledBytecode);
            _singleShader       = new PixelShader(device, singleBytecode);
            _blendState         = new BlendState(device, BlendStateDescription.Default());
            var rasterizerDesc = RasterizerStateDescription.Default();
            rasterizerDesc.CullMode = CullMode.None;

            var depthDesc = DepthStencilStateDescription.Default();
            depthDesc.IsDepthEnabled = false;
            depthDesc.DepthWriteMask = DepthWriteMask.Zero;

            _rasterizerState    = new RasterizerState(device, rasterizerDesc);
            _depthState         = new DepthStencilState(device, depthDesc);
            _constants          = new Buffer(device, Marshal.SizeOf<ContentDepthConstants>(), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0);

            return true;
        }

        private void ReleaseResources() {
            _source?.Dispose();
            _source     = null;
            _sourceView = null;

            _copyView?.Dispose();
            _copy?.Dispose();
            _vertexShader?.Dispose();
            _multisampledShader?.Dispose();
            _singleShader?.Dispose();
            _rasterizerState?.Dispose();
            _depthState?.Dispose();
            _blendState?.Dispose();
            _constants?.Dispose();

            _copyView           = null;
            _copy               = null;
            _vertexShader       = null;
            _multisampledShader = null;
            _singleShader       = null;
            _rasterizerState    = null;
            _depthState         = null;
            _blendState         = null;
            _constants          = null;
            _device             = null;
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
