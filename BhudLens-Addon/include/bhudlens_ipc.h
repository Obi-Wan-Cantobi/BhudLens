#pragma once

#include <cstddef>
#include <cstdint>

// Mirrored by BhudLens-Module/Ipc/SharedBlock.cs. Any layout change must bump IPC_VERSION.
// UI and World layers are produced by the module, Depth by the addon. Reading[layer] is written by that layer's consumer.
// Each ring slot carries the camera its frame was drawn with, written before the slot is published.
// Camera fields are in MumbleLink space (left-handed, y up); the right axis is cross(up, front).

namespace bhudlens {

    constexpr uint64_t IPC_MAGIC        = 0x534E454C44554842ull; // "BHUDLENS"
    constexpr uint32_t IPC_VERSION      = 8;
    constexpr uint32_t IPC_MAPPING_SIZE = 4096;
    constexpr uint32_t RING_SIZE        = 3;
    constexpr uint64_t STALE_MS         = 500;

    enum Layer : uint32_t {
        LAYER_UI    = 0,
        LAYER_WORLD = 1,
        LAYER_DEPTH = 2,
        LAYER_COUNT = 3
    };

    constexpr uint32_t READING_SLOTS = 4;

    enum CameraField : uint32_t {
        CAMERA_FRONT  = 0,
        CAMERA_UP     = 3,
        CAMERA_FOV    = 6,
        CAMERA_ASPECT = 7,
        CAMERA_Z_FAR    = 8,
        CAMERA_POSITION = 9,
        CAMERA_VIEWPORT = 12,
        CAMERA_FIELDS   = 16
    };

    enum ModuleFlags : uint32_t {
        MF_ACTIVE      = 1 << 0,
        MF_WORLD_SPLIT = 1 << 1,
        MF_OCCLUSION   = 1 << 2
    };

    enum AddonFlags : uint32_t {
        AF_ACTIVE      = 1 << 0,
        AF_COMPOSITING = 1 << 1,
        AF_GOOD_RENDER = 1 << 2,
        AF_GPU_FAILED  = 1 << 3,
        AF_DEPTH       = 1 << 4
    };

    enum Host : uint32_t {
        HOST_NONE   = 0,
        HOST_NEXUS  = 1,
        HOST_ARCDPS = 2
    };

    struct LayerBlock {
        uint32_t Width;
        uint32_t Height;
        uint32_t Format;
        int32_t  Latest;
        uint32_t Valid;
        uint32_t Reserved;
        uint64_t Frame;
        uint64_t Handles[RING_SIZE];
        uint64_t Frames[RING_SIZE];
        uint64_t DepthHandles[RING_SIZE]; // World layer: each slot's elements' own view depth (R32F), 0 where none
        float    Cameras[RING_SIZE][CAMERA_FIELDS];
    };

    // RTAPI's frame-synchronized camera and character, forwarded as is (MumbleLink space when RTAPI matches it).
    // Sequence is odd while the addon writes.
    struct RealTimeBlock {
        uint64_t Sequence;
        uint64_t Updated;
        uint32_t Valid;
        uint32_t GameState;
        uint32_t MapId;
        uint32_t IsActionCamera;
        float    CameraPosition[3];
        float    CameraFacing[3];
        float    CameraFov;
        float    CharacterPosition[3];
        float    CharacterFacing[3];
        float    Reserved;
    };

    struct Block {
        uint64_t Magic;
        uint32_t Version;
        uint32_t Size;

        uint32_t ModulePid;
        uint32_t ModuleFlags;
        uint64_t ModuleHeartbeat;
        int64_t  ModuleLuid;
        uint32_t WorldMoment;
        uint32_t ModuleReserved;

        uint32_t AddonPid;
        uint32_t AddonFlags;
        uint64_t AddonHeartbeat;
        int64_t  AddonLuid;
        uint32_t AddonHost;
        uint32_t AddonVersion;
        uint32_t AddonBuild;       // the running addon's PE link timestamp
        uint32_t AddonReserved;
        int32_t  Reading[READING_SLOTS];
        uint64_t AddonFrames;

        LayerBlock Layers[LAYER_COUNT];

        RealTimeBlock RealTime;
    };

    static_assert(sizeof(LayerBlock)                == 296, "LayerBlock layout changed");
    static_assert(offsetof(Block, AddonPid)         == 48,  "Block layout changed");
    static_assert(offsetof(Block, Layers)           == 112, "Block layout changed");
    static_assert(sizeof(RealTimeBlock)             == 88,  "RealTimeBlock layout changed");
    static_assert(sizeof(Block)                     == 1088, "Block layout changed");
    static_assert(sizeof(Block)                     <= IPC_MAPPING_SIZE, "Block exceeds mapping");

}
