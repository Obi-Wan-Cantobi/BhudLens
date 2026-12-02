using System;
using System.Reflection;
using Blish_HUD;
using Gw2Sharp.Mumble;

namespace BhudLens.Interop {

    // Installs RealTimeMumbleClient in place of Blish HUD's MumbleLink client, re-installing it if Blish HUD replaces
    // its client, and puts the original back when disabled or unloaded.
    internal sealed class MumbleOverride : IDisposable {

        private static readonly Logger Logger = Logger.GetLogger<MumbleOverride>();

        private static readonly MethodInfo _rawClientSetter = typeof(Gw2MumbleService).GetProperty(nameof(Gw2MumbleService.RawClient))?.GetSetMethod(true);

        private readonly RealTimeSource _source;

        private bool _failed;

        public MumbleOverride(RealTimeSource verifier) {
            _source = verifier;
        }

        public void Update(bool enabled) {
            _source.Enabled = enabled && !_failed;

            var current = GameService.Gw2Mumble.RawClient;
            if (current == null) return;

            if (_source.Enabled && !(current is RealTimeMumbleClient)) {
                SetRawClient(new RealTimeMumbleClient(current, _source));
            } else if (!_source.Enabled && current is RealTimeMumbleClient wrapper) {
                SetRawClient(wrapper.Inner);
            }
        }

        private void SetRawClient(IGw2MumbleClient client) {
            if (_rawClientSetter == null) {
                _failed = true;
                Logger.Warn("This version of Blish HUD doesn't allow replacing its MumbleLink client. RTAPI is disabled.");
                return;
            }

            try {
                _rawClientSetter.Invoke(GameService.Gw2Mumble, new object[] { client });
            } catch (Exception ex) {
                _failed = true;
                Logger.Warn(ex, "Failed to replace Blish HUD's MumbleLink client. RTAPI is disabled.");
            }
        }

        public void Dispose() {
            if (GameService.Gw2Mumble.RawClient is RealTimeMumbleClient wrapper) {
                SetRawClient(wrapper.Inner);
            }

            _source.Enabled = false;
        }

    }
}
