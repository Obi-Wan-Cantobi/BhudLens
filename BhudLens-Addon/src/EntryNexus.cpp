#include "Addon.h"
#include "Version.h"

#include "thirdparty/Nexus.h"

namespace {

    AddonAPI_t*       g_api = nullptr;
    AddonDefinition_t g_definition{};

    void NexusLog(const char* message) {
        if (g_api != nullptr && g_api->Log != nullptr) {
            g_api->Log(LOGL_INFO, "BhudLens", message);
        }
    }

    void NexusRender() {
        bhudlens::Addon::Instance().Render();
    }

    void NexusLoad(AddonAPI_t* api) {
        g_api = api;

        bhudlens::Addon::Instance().SetDataLinkGetter(api->DataLink_Get);

        if (bhudlens::Addon::Instance().Load(api->SwapChain, bhudlens::HOST_NEXUS, &NexusLog)) {
            g_api->GUI_Register(RT_Render, &NexusRender);
        }
    }

    void NexusUnload() {
        if (g_api != nullptr) {
            g_api->GUI_Deregister(&NexusRender);
        }

        bhudlens::Addon::Instance().Unload(bhudlens::HOST_NEXUS);
        g_api = nullptr;
    }

}

extern "C" __declspec(dllexport) AddonDefinition_t* GetAddonDef() {
    g_definition.Signature   = BHUDLENS_SIGNATURE;
    g_definition.APIVersion  = NEXUS_API_VERSION;
    g_definition.Name        = "BhudLens";
    g_definition.Version     = { BHUDLENS_VERSION_MAJOR, BHUDLENS_VERSION_MINOR, BHUDLENS_VERSION_PATCH, 0 };
    g_definition.Author      = "Obi Wan Cantobi";
    g_definition.Description = "Renders Blish HUD directly inside Guild Wars 2.";
    g_definition.Load        = &NexusLoad;
    g_definition.Unload      = &NexusUnload;
    g_definition.Flags       = AF_None;
    // Nexus installs the highest release whose tag is a plain version (v1.2.3) above ours, taking its first .dll asset.
    g_definition.Provider    = UP_GitHub;
    g_definition.UpdateLink  = "https://github.com/Obi-Wan-Cantobi/BhudLens";

    return &g_definition;
}
