using Gw2Sharp.Models;
using Gw2Sharp.Mumble;
using Gw2Sharp.Mumble.Models;

namespace BhudLens.Interop {

    // Stands in for Blish HUD's MumbleLink client, passing everything through except the camera and avatar placement,
    // which come from RTAPI while it is available. Blish HUD reads these once per frame, before the world updates.
    internal sealed class RealTimeMumbleClient : IGw2MumbleClient {

        private readonly IGw2MumbleClient    _inner;
        private readonly RealTimeSource    _source;

        private RealTimeSnapshot _snapshot;
        private bool             _override;

        public IGw2MumbleClient Inner => _inner;

        public RealTimeMumbleClient(IGw2MumbleClient inner, RealTimeSource verifier) {
            _inner    = inner;
            _source = verifier;
        }

        public void Update() {
            _inner.Update();

            _override = _source.Evaluate(_inner, out _snapshot);
        }

        public Coordinates3 AvatarPosition => _override ? _snapshot.CharacterPosition : _inner.AvatarPosition;
        public Coordinates3 AvatarFront    => _override ? _snapshot.CharacterFacing   : _inner.AvatarFront;
        public Coordinates3 CameraPosition => _override ? _snapshot.CameraPosition    : _inner.CameraPosition;
        public Coordinates3 CameraFront    => _override ? _snapshot.CameraFacing      : _inner.CameraFront;
        public double       FieldOfView    => _override ? _snapshot.FieldOfView       : _inner.FieldOfView;

        public IGw2MumbleClient this[string name] => _inner[name];

        public bool              IsAvailable              => _inner.IsAvailable;
        public int               Version                  => _inner.Version;
        public int               Tick                     => _inner.Tick;
        public string            Name                     => _inner.Name;
        public string            ServerAddress            => _inner.ServerAddress;
        public ushort            ServerPort               => _inner.ServerPort;
        public int               BuildId                  => _inner.BuildId;
        public bool              IsMapOpen                => _inner.IsMapOpen;
        public bool              IsCompassTopRight        => _inner.IsCompassTopRight;
        public bool              IsCompassRotationEnabled => _inner.IsCompassRotationEnabled;
        public bool              DoesGameHaveFocus        => _inner.DoesGameHaveFocus;
        public bool              IsCompetitiveMode        => _inner.IsCompetitiveMode;
        public bool              DoesAnyInputHaveFocus    => _inner.DoesAnyInputHaveFocus;
        public bool              IsInCombat               => _inner.IsInCombat;
        public Size              Compass                  => _inner.Compass;
        public double            CompassRotation          => _inner.CompassRotation;
        public Coordinates2      PlayerLocationMap        => _inner.PlayerLocationMap;
        public Coordinates2      MapCenter                => _inner.MapCenter;
        public double            MapScale                 => _inner.MapScale;
        public uint              ProcessId                => _inner.ProcessId;
        public MountType         Mount                    => _inner.Mount;
        public int               MapId                    => _inner.MapId;
        public MapType           MapType                  => _inner.MapType;
        public uint              ShardId                  => _inner.ShardId;
        public uint              Instance                 => _inner.Instance;
        public string            RawIdentity              => _inner.RawIdentity;
        public string            CharacterName            => _inner.CharacterName;
        public ProfessionType    Profession               => _inner.Profession;
        public int               Specialization           => _inner.Specialization;
        public RaceType          Race                     => _inner.Race;
        public int               TeamColorId              => _inner.TeamColorId;
        public bool              IsCommander              => _inner.IsCommander;
        public UiSize            UiSize                   => _inner.UiSize;

        // The inner client belongs to Blish HUD, which disposes it when it replaces or restores it.
        public void Dispose() { /* NOOP */ }

    }
}
