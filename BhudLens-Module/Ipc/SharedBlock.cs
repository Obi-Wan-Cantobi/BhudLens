using System;
using Blish_HUD;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;

namespace BhudLens.Ipc {

    // Mirrors BhudLens-Addon/include/bhudlens_ipc.h. Any layout change must bump IPC_VERSION.

    internal static class IpcConstants {

        public const ulong IPC_MAGIC        = 0x534E454C44554842ul;
        public const uint  IPC_VERSION      = 8;
        public const int   IPC_MAPPING_SIZE = 4096;
        public const int   RING_SIZE        = 3;
        public const ulong STALE_MS         = 500;

        public const int LAYER_UI    = 0;
        public const int LAYER_WORLD = 1;
        public const int LAYER_DEPTH = 2;
        public const int LAYER_COUNT = 3;

        public const int MODULE_LAYER_COUNT = 2;

        public const int READING_SLOTS = 4;

        public const int CAMERA_FRONT  = 0;
        public const int CAMERA_UP     = 3;
        public const int CAMERA_FOV    = 6;
        public const int CAMERA_ASPECT = 7;
        public const int CAMERA_Z_FAR    = 8;
        public const int CAMERA_POSITION = 9;
        public const int CAMERA_VIEWPORT = 12;
        public const int CAMERA_FIELDS   = 16;

    }

    [Flags]
    internal enum ModuleFlags : uint {
        None       = 0,
        Active     = 1 << 0,
        WorldSplit = 1 << 1,
        Occlusion  = 1 << 2
    }

    [Flags]
    internal enum AddonFlags : uint {
        None        = 0,
        Active      = 1 << 0,
        Compositing = 1 << 1,
        GoodRender  = 1 << 2,
        GpuFailed   = 1 << 3,
        Depth       = 1 << 4
    }

    internal enum AddonHost : uint {
        None   = 0,
        Nexus  = 1,
        ArcDps = 2
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal unsafe struct LayerBlock {
        public uint  Width;
        public uint  Height;
        public uint  Format;
        public int   Latest;
        public uint  Valid;
        public uint  Reserved;
        public ulong Frame;

        public fixed ulong Handles[IpcConstants.RING_SIZE];
        public fixed ulong Frames[IpcConstants.RING_SIZE];
        public fixed ulong DepthHandles[IpcConstants.RING_SIZE];

        public fixed float Cameras[IpcConstants.RING_SIZE * IpcConstants.CAMERA_FIELDS];
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal unsafe struct RealTimeBlock {
        public ulong Sequence;
        public ulong Updated;
        public uint  Valid;
        public uint  GameState;
        public uint  MapId;
        public uint  IsActionCamera;

        public fixed float CameraPosition[3];
        public fixed float CameraFacing[3];
        public float       CameraFov;
        public fixed float CharacterPosition[3];
        public fixed float CharacterFacing[3];
        public float       Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal unsafe struct Block {
        public ulong Magic;
        public uint  Version;
        public uint  Size;

        public uint  ModulePid;
        public uint  ModuleFlags;
        public ulong ModuleHeartbeat;
        public long  ModuleLuid;
        public uint  WorldMoment;
        public uint  ModuleReserved;

        public uint  AddonPid;
        public uint  AddonFlags;
        public ulong AddonHeartbeat;
        public long  AddonLuid;
        public uint  AddonHost;
        public uint  AddonVersion;
        public uint  AddonBuild;
        public uint  AddonReserved;

        public fixed int Reading[IpcConstants.READING_SLOTS];

        public ulong AddonFrames;

        public LayerBlock UiLayer;
        public LayerBlock WorldLayer;
        public LayerBlock DepthLayer;

        public RealTimeBlock RealTime;
    }

    internal sealed unsafe class SharedBlock : IDisposable {

        private static readonly Logger Logger = Logger.GetLogger<SharedBlock>();

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        public static ulong Now => GetTickCount64();

        private readonly MemoryMappedFile         _file;
        private readonly MemoryMappedViewAccessor _view;

        private byte* _pointer;

        public int    ProcessId { get; }
        public Block* Data      { get; private set; }

        private SharedBlock(int processId, MemoryMappedFile file, MemoryMappedViewAccessor view) {
            this.ProcessId = processId;

            _file = file;
            _view = view;

            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref _pointer);
            this.Data = (Block*)(_pointer + _view.PointerOffset);
        }

        public static SharedBlock Open(int processId) {
            if (sizeof(LayerBlock) != 296 || sizeof(RealTimeBlock) != 88 || sizeof(Block) != 1088) {
                Logger.Error("Shared block layout does not match the addon ({0}/{1} bytes).", sizeof(LayerBlock), sizeof(Block));
                return null;
            }

            try {
                var file  = MemoryMappedFile.CreateOrOpen($"BhudLens.v{IpcConstants.IPC_VERSION}.{processId}", IpcConstants.IPC_MAPPING_SIZE);
                var view  = file.CreateViewAccessor(0, IpcConstants.IPC_MAPPING_SIZE);
                var block = new SharedBlock(processId, file, view);

                block.Initialize();

                return block;
            } catch (Exception ex) {
                Logger.Warn(ex, "Failed to open the BhudLens shared block for process {0}.", processId);
                return null;
            }
        }

        // An addon built against another IPC version creates its block under that version's name.
        public static uint FindMismatchedAddon(int processId) {
            for (uint version = 1; version <= IpcConstants.IPC_VERSION + 4; version++) {
                if (version == IpcConstants.IPC_VERSION) continue;

                try {
                    using (MemoryMappedFile.OpenExisting($"BhudLens.v{version}.{processId}", MemoryMappedFileRights.Read)) {
                        return version;
                    }
                } catch (Exception) { /* NOOP */ }
            }

            return 0;
        }

        private void Initialize() {
            Volatile.Write(ref this.Data->Magic,     IpcConstants.IPC_MAGIC);
            Volatile.Write(ref this.Data->Version,   IpcConstants.IPC_VERSION);
            Volatile.Write(ref this.Data->Size,      (uint)sizeof(Block));
            Volatile.Write(ref this.Data->ModulePid, (uint)System.Diagnostics.Process.GetCurrentProcess().Id);

            for (int i = 0; i < IpcConstants.MODULE_LAYER_COUNT; i++) {
                var layer = GetLayer(i);
                Volatile.Write(ref layer->Valid,  0u);
                Volatile.Write(ref layer->Latest, -1);
            }
        }

        public bool TryReadRealTime(out Interop.RealTimeSnapshot snapshot) {
            snapshot = default;

            var shared = &this.Data->RealTime;

            for (int attempt = 0; attempt < 3; attempt++) {
                ulong before = Volatile.Read(ref shared->Sequence);
                if ((before & 1) != 0) continue;

                bool  valid   = shared->Valid != 0;
                ulong updated = shared->Updated;

                snapshot = new Interop.RealTimeSnapshot() {
                    CameraPosition    = ToCoordinates(shared->CameraPosition),
                    CameraFacing      = ToCoordinates(shared->CameraFacing),
                    CharacterPosition = ToCoordinates(shared->CharacterPosition),
                    CharacterFacing   = ToCoordinates(shared->CharacterFacing),
                    FieldOfView       = shared->CameraFov,
                    GameState         = shared->GameState,
                    MapId             = shared->MapId
                };

                if (Volatile.Read(ref shared->Sequence) != before) continue;

                return valid && Now - updated < IpcConstants.STALE_MS;
            }

            return false;
        }

        private static Gw2Sharp.Models.Coordinates3 ToCoordinates(float* values) {
            return new Gw2Sharp.Models.Coordinates3(values[0], values[1], values[2]);
        }

        public static float* GetCamera(LayerBlock* layer, int slot) {
            return layer->Cameras + slot * IpcConstants.CAMERA_FIELDS;
        }

        public LayerBlock* GetLayer(int layer) {
            return &this.Data->UiLayer + layer;
        }

        public int GetReading(int layer) {
            return Volatile.Read(ref this.Data->Reading[layer]);
        }

        public void SetReading(int layer, int index) {
            Volatile.Write(ref this.Data->Reading[layer], index);
        }

        public ModuleFlags ModuleFlags {
            get => (ModuleFlags)Volatile.Read(ref this.Data->ModuleFlags);
            set => Volatile.Write(ref this.Data->ModuleFlags, (uint)value);
        }

        public AddonFlags AddonFlags => (AddonFlags)Volatile.Read(ref this.Data->AddonFlags);

        public AddonHost AddonHost => (AddonHost)Volatile.Read(ref this.Data->AddonHost);

        public long AddonLuid => Volatile.Read(ref this.Data->AddonLuid);

        public uint AddonVersion => Volatile.Read(ref this.Data->AddonVersion);

        public uint AddonBuild => Volatile.Read(ref this.Data->AddonBuild);

        public bool IsAddonAlive {
            get {
                ulong beat = Volatile.Read(ref this.Data->AddonHeartbeat);
                return beat != 0
                    && (this.AddonFlags & AddonFlags.Active) != 0
                    && Now - beat < IpcConstants.STALE_MS;
            }
        }

        public void Heartbeat(ModuleFlags flags, long luid, uint worldMoment) {
            Volatile.Write(ref this.Data->ModuleLuid,  luid);
            Volatile.Write(ref this.Data->WorldMoment, worldMoment);
            this.ModuleFlags = flags;
            Volatile.Write(ref this.Data->ModuleHeartbeat, Now);
        }

        public void Dispose() {
            if (this.Data != null) {
                Volatile.Write(ref this.Data->ModuleFlags,     0u);
                Volatile.Write(ref this.Data->ModuleHeartbeat, 0ul);

                for (int i = 0; i < IpcConstants.MODULE_LAYER_COUNT; i++) {
                    Volatile.Write(ref GetLayer(i)->Valid, 0u);
                }

                this.Data = null;
            }

            if (_pointer != null) {
                _view.SafeMemoryMappedViewHandle.ReleasePointer();
                _pointer = null;
            }

            _view?.Dispose();
            _file?.Dispose();
        }

    }
}
