using System;
using System.Runtime.InteropServices;
using BhudLens.Interop;

namespace BhudLens.Overlay {

    // The overlay window must keep its position over the game so Blish HUD's input mapping stays correct,
    // so it is hidden by fading the layered window rather than by moving or hiding it.
    internal sealed class OverlayVisibility : IDisposable {

        private const uint LWA_ALPHA = 0x2;

        private const int REAPPLY_MS = 1000;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        private bool _hidden;
        private int  _lastApplied;

        public bool IsHidden => _hidden;

        public void Update(bool hide) {
            if (hide == _hidden && (!hide || unchecked(Environment.TickCount - _lastApplied) < REAPPLY_MS)) return;

            Apply(hide);
        }

        private void Apply(bool hide) {
            var handle = BlishInternals.FormHandle;
            if (handle == IntPtr.Zero) return;

            SetLayeredWindowAttributes(handle, 0, hide ? (byte)0 : (byte)255, LWA_ALPHA);

            _hidden      = hide;
            _lastApplied = Environment.TickCount;
        }

        public void Dispose() {
            Apply(false);
        }

    }
}
