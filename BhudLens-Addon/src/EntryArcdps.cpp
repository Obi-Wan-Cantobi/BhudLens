#include "Addon.h"
#include "Version.h"

#include "arcdps.h"

namespace {

    using ArcLog = void (*)(char* message);

    arcdps_exports g_exports{};
    void*          g_swapChain    = nullptr;
    uint32_t       g_imguiVersion = 0;
    ArcLog         g_arcLog       = nullptr;

    void ArcdpsLog(const char* message) {
        if (g_arcLog == nullptr) return;

        char buffer[600];
        snprintf(buffer, sizeof(buffer), "BhudLens: %s", message);
        g_arcLog(buffer);
    }

    void ArcdpsImgui(uint32_t notCharselOrLoading, uint32_t hideIfCombatOrOoc) {
        bhudlens::Addon::Instance().Render();
    }

    void* ArcdpsInit() {
        auto& addon = bhudlens::Addon::Instance();

        g_exports           = arcdps_exports{};
        g_exports.imguivers = g_imguiVersion;
        g_exports.out_name  = "BhudLens";
        g_exports.out_build = BHUDLENS_VERSION_STRING;

        if (!addon.Load(g_swapChain, bhudlens::HOST_ARCDPS, &ArcdpsLog)) {
            g_exports.sig  = 0;
            g_exports.size = reinterpret_cast<uintptr_t>("BhudLens is unavailable (DirectX 11 required or already loaded).");
            return &g_exports;
        }

        g_exports.size  = sizeof(arcdps_exports);
        g_exports.sig   = BHUDLENS_SIGNATURE;
        g_exports.imgui = reinterpret_cast<void*>(&ArcdpsImgui);

        return &g_exports;
    }

    void ArcdpsRelease() {
        auto& addon = bhudlens::Addon::Instance();
        if (addon.IsLoaded()) {
            addon.Unload();
        }
    }

}

extern "C" __declspec(dllexport) void* get_init_addr(char* arcVersion, void* imguiContext, void* id3dptr, HMODULE arcDll, void* mallocFn, void* freeFn, uint32_t imguiVersion) {
    g_swapChain    = id3dptr;
    g_imguiVersion = imguiVersion;
    g_arcLog       = arcDll != nullptr ? reinterpret_cast<ArcLog>(GetProcAddress(arcDll, "e3")) : nullptr;

    return reinterpret_cast<void*>(&ArcdpsInit);
}

extern "C" __declspec(dllexport) void* get_release_addr() {
    return reinterpret_cast<void*>(&ArcdpsRelease);
}
