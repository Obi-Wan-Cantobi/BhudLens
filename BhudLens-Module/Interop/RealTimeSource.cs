using BhudLens.Ipc;
using Gw2Sharp.Models;
using Gw2Sharp.Mumble;

namespace BhudLens.Interop {

    internal enum RealTimeState {
        Disabled,
        Unavailable,
        Active
    }

    internal struct RealTimeSnapshot {
        public Coordinates3 CameraPosition;
        public Coordinates3 CameraFacing;
        public Coordinates3 CharacterPosition;
        public Coordinates3 CharacterFacing;
        public double       FieldOfView;
        public uint         GameState;
        public uint         MapId;
    }

    internal sealed class RealTimeSource {

        private const uint GAME_STATE_GAMEPLAY = 4;

        private readonly System.Func<SharedBlock> _block;

        public bool Enabled { get; set; }

        public RealTimeState State { get; private set; } = RealTimeState.Disabled;

        public RealTimeSnapshot? Latest { get; private set; }

        public RealTimeSource(System.Func<SharedBlock> block) {
            _block = block;
        }

        // RTAPI's values are used during gameplay on the map MumbleLink reports; loading screens and map changes fall back.
        public bool Evaluate(IGw2MumbleClient mumble, out RealTimeSnapshot snapshot) {
            snapshot = default;

            if (!this.Enabled) {
                this.State  = RealTimeState.Disabled;
                this.Latest = null;
                return false;
            }

            var block = _block();
            if (block == null || !block.TryReadRealTime(out snapshot)) {
                this.State  = RealTimeState.Unavailable;
                this.Latest = null;
                return false;
            }

            this.State  = RealTimeState.Active;
            this.Latest = snapshot;

            return snapshot.GameState == GAME_STATE_GAMEPLAY && snapshot.MapId == mumble.MapId;
        }

    }
}
