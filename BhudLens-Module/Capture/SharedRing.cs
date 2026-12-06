using System;
using System.Threading;
using BhudLens.Ipc;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using D3D11Texture2D = SharpDX.Direct3D11.Texture2D;
using Device = SharpDX.Direct3D11.Device;
using DXGIResource = SharpDX.DXGI.Resource;

namespace BhudLens.Capture {
    internal sealed unsafe class SharedRing : IDisposable {

        private readonly D3D11Texture2D[] _textures = new D3D11Texture2D[IpcConstants.RING_SIZE];
        private readonly KeyedMutex[]     _mutexes  = new KeyedMutex[IpcConstants.RING_SIZE];

        private readonly D3D11Texture2D[] _depthTextures = new D3D11Texture2D[IpcConstants.RING_SIZE];
        private readonly KeyedMutex[]     _depthMutexes  = new KeyedMutex[IpcConstants.RING_SIZE];
        private readonly RenderTargetView[] _depthViews  = new RenderTargetView[IpcConstants.RING_SIZE];

        public int    Width  { get; private set; }
        public int    Height { get; private set; }
        public Format Format { get; private set; } = Format.Unknown;

        private ulong _frame;

        public bool WithDepth { get; private set; }

        public void Ensure(Device device, LayerBlock* layer, int width, int height, Format format, bool withDepth = false) {
            if (_textures[0] != null && this.Width == width && this.Height == height && this.Format == format && this.WithDepth == withDepth) return;

            Volatile.Write(ref layer->Valid,  0u);
            Volatile.Write(ref layer->Latest, -1);

            ReleaseTextures();

            var desc = new Texture2DDescription() {
                Width             = width,
                Height            = height,
                MipLevels         = 1,
                ArraySize         = 1,
                Format            = format,
                SampleDescription = new SampleDescription(1, 0),
                Usage             = ResourceUsage.Default,
                BindFlags         = BindFlags.ShaderResource | BindFlags.RenderTarget,
                CpuAccessFlags    = CpuAccessFlags.None,
                OptionFlags       = ResourceOptionFlags.SharedKeyedmutex
            };

            for (int i = 0; i < IpcConstants.RING_SIZE; i++) {
                _textures[i] = new D3D11Texture2D(device, desc);
                _mutexes[i]  = _textures[i].QueryInterface<KeyedMutex>();

                using (var resource = _textures[i].QueryInterface<DXGIResource>()) {
                    Volatile.Write(ref layer->Handles[i], (ulong)resource.SharedHandle.ToInt64());
                }

                Volatile.Write(ref layer->Frames[i], 0ul);

                if (withDepth) {
                    var depthDesc = desc;
                    depthDesc.Format = Format.R32_Float;

                    _depthTextures[i] = new D3D11Texture2D(device, depthDesc);
                    _depthMutexes[i]  = _depthTextures[i].QueryInterface<KeyedMutex>();
                    _depthViews[i]    = new RenderTargetView(device, _depthTextures[i]);

                    using (var resource = _depthTextures[i].QueryInterface<DXGIResource>()) {
                        Volatile.Write(ref layer->DepthHandles[i], (ulong)resource.SharedHandle.ToInt64());
                    }
                } else {
                    Volatile.Write(ref layer->DepthHandles[i], 0ul);
                }
            }

            this.WithDepth = withDepth;

            this.Width  = width;
            this.Height = height;
            this.Format = format;

            Volatile.Write(ref layer->Width,  (uint)width);
            Volatile.Write(ref layer->Height, (uint)height);
            Volatile.Write(ref layer->Format, (uint)format);
        }

        public bool Publish(DeviceContext context, D3D11Texture2D source, bool multisampled, LayerBlock* layer, int reading, MumbleCamera? camera, Func<RenderTargetView, bool> writeDepth = null) {
            if (_textures[0] == null) return false;

            int latest = Volatile.Read(ref layer->Latest);

            for (int step = 1; step <= IpcConstants.RING_SIZE; step++) {
                int index = ((latest < 0 ? 0 : latest) + step) % IpcConstants.RING_SIZE;

                if (index == reading) continue;

                if (_mutexes[index].Acquire(0, 0).Code != 0) continue;

                if (multisampled) {
                    context.ResolveSubresource(source, 0, _textures[index], 0, this.Format);
                } else {
                    context.CopyResource(source, _textures[index]);
                }

                _mutexes[index].Release(0);

                if (_depthTextures[index] != null && writeDepth != null && _depthMutexes[index].Acquire(0, 0).Code == 0) {
                    writeDepth(_depthViews[index]);
                    _depthMutexes[index].Release(0);
                }

                context.Flush();

                _frame++;

                camera?.Write(SharedBlock.GetCamera(layer, index));

                Volatile.Write(ref layer->Frames[index], _frame);
                Volatile.Write(ref layer->Frame,         _frame);
                Volatile.Write(ref layer->Latest,        index);
                Volatile.Write(ref layer->Valid,         1u);

                return true;
            }

            return false;
        }

        private void ReleaseTextures() {
            for (int i = 0; i < IpcConstants.RING_SIZE; i++) {
                _mutexes[i]?.Dispose();
                _textures[i]?.Dispose();
                _depthViews[i]?.Dispose();
                _depthMutexes[i]?.Dispose();
                _depthTextures[i]?.Dispose();

                _mutexes[i]       = null;
                _textures[i]      = null;
                _depthMutexes[i]  = null;
                _depthViews[i]    = null;
                _depthTextures[i] = null;
            }

            this.Format = Format.Unknown;
        }

        public void Dispose() {
            ReleaseTextures();
        }

    }
}
