using System;
using System.Reflection;
using Microsoft.Xna.Framework.Graphics;
using D3D11 = SharpDX.Direct3D11;

namespace BhudLens.Interop {

    // Most world entities only read depth, which leaves no record of where they are. During the depth-only world pass,
    // MonoGame's per-device DepthRead state is pointed at a native state that also writes depth, so each entity leaves
    // its own depth behind for camera correction.
    internal sealed class DepthWriteOverride : IDisposable {

        private const BindingFlags INSTANCE_FLAGS = BindingFlags.Instance | BindingFlags.NonPublic;

        private static readonly FieldInfo _depthReadField = typeof(GraphicsDevice).GetField("_depthStencilStateDepthRead", INSTANCE_FLAGS);
        private static readonly FieldInfo _dirtyField     = typeof(GraphicsDevice).GetField("_depthStencilStateDirty",     INSTANCE_FLAGS);
        private static readonly FieldInfo _nativeField    = typeof(DepthStencilState).GetField("_state",                   INSTANCE_FLAGS);

        private static readonly object Dirty = true;

        public static bool IsSupported => _depthReadField != null && _dirtyField != null && _nativeField != null;

        private D3D11.Device            _device;
        private D3D11.DepthStencilState _writing;
        private DepthStencilState       _overridden;
        private object                  _original;

        public void Enable(GraphicsDevice graphicsDevice) {
            if (!IsSupported || _overridden != null) return;

            var state = _depthReadField.GetValue(graphicsDevice) as DepthStencilState;
            if (state == null) return;

            EnsureState(BlishInternals.GetDevice(graphicsDevice));

            _overridden = state;
            _original   = _nativeField.GetValue(state);

            _nativeField.SetValue(state, _writing);
            _dirtyField.SetValue(graphicsDevice, Dirty);
        }

        public void Disable(GraphicsDevice graphicsDevice) {
            if (_overridden == null) return;

            _nativeField.SetValue(_overridden, _original);
            _dirtyField.SetValue(graphicsDevice, Dirty);

            _overridden = null;
            _original   = null;
        }

        private void EnsureState(D3D11.Device device) {
            if (_writing != null && _device == device) return;

            _writing?.Dispose();

            var stencilOp = new D3D11.DepthStencilOperationDescription() {
                Comparison         = D3D11.Comparison.Always,
                PassOperation      = D3D11.StencilOperation.Keep,
                FailOperation      = D3D11.StencilOperation.Keep,
                DepthFailOperation = D3D11.StencilOperation.Keep
            };

            _device  = device;
            _writing = new D3D11.DepthStencilState(device, new D3D11.DepthStencilStateDescription() {
                IsDepthEnabled   = true,
                DepthWriteMask   = D3D11.DepthWriteMask.All,
                DepthComparison  = D3D11.Comparison.LessEqual,
                IsStencilEnabled = false,
                StencilReadMask  = 0xFF,
                StencilWriteMask = 0xFF,
                FrontFace        = stencilOp,
                BackFace         = stencilOp
            });
        }

        public void Dispose() {
            _writing?.Dispose();
            _writing = null;
            _device  = null;
        }

    }
}
