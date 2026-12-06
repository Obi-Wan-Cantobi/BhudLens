using System;
using System.Threading;
using Blish_HUD;
using BhudLens.Interop;
using BhudLens.Ipc;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using D3D11 = SharpDX.Direct3D11;

namespace BhudLens.Capture {
    internal sealed unsafe class FramePublisher : IDisposable {

        private static readonly Logger Logger = Logger.GetLogger<FramePublisher>();

        private readonly SharedBlock  _block;
        private readonly SharedRing[] _rings = { new SharedRing(), new SharedRing() };

        private bool _failed;

        public FramePublisher(SharedBlock block) {
            _block = block;
        }

        public void PublishUi(GraphicsDevice graphicsDevice) {
            var view = BlishInternals.GetBackBufferView(graphicsDevice);
            if (view == null) return;

            using (var resource = view.Resource)
            using (var backBuffer = resource.QueryInterface<D3D11.Texture2D>()) {
                Publish(IpcConstants.LAYER_UI, graphicsDevice, backBuffer, null);
            }
        }

        public void PublishWorld(GraphicsDevice graphicsDevice, RenderTarget2D target, MumbleCamera camera, Func<D3D11.RenderTargetView, bool> writeDepth) {
            var texture = BlishInternals.GetTexture(target);
            if (texture == null) return;

            Publish(IpcConstants.LAYER_WORLD, graphicsDevice, texture, camera, writeDepth);
        }

        public void InvalidateWorld() {
            Volatile.Write(ref _block.GetLayer(IpcConstants.LAYER_WORLD)->Valid, 0u);
        }

        private void Publish(int layerIndex, GraphicsDevice graphicsDevice, D3D11.Texture2D source, MumbleCamera? camera, Func<D3D11.RenderTargetView, bool> writeDepth = null) {
            if (_failed) return;

            var device  = BlishInternals.GetDevice(graphicsDevice);
            var context = BlishInternals.GetContext(graphicsDevice);
            var layer   = _block.GetLayer(layerIndex);
            var desc    = source.Description;

            bool multisampled = desc.SampleDescription.Count > 1;

            try {
                _rings[layerIndex].Ensure(device, layer, desc.Width, desc.Height, desc.Format, writeDepth != null);
                _rings[layerIndex].Publish(context, source, multisampled, layer, _block.GetReading(layerIndex), camera, writeDepth);
            } catch (Exception ex) {
                _failed = true;
                Logger.Error(ex, "Failed to publish a frame. BhudLens has stopped publishing until it is reloaded.");
            }
        }

        public void Reset() {
            Dispose();
            _failed = false;
        }

        public void Dispose() {
            foreach (var ring in _rings) {
                ring.Dispose();
            }
        }

    }
}
