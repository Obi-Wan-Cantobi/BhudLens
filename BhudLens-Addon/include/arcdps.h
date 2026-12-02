#pragma once

#include <cstdint>

// From https://www.deltaconnected.com/arcdps/api/README.txt

struct arcdps_exports {
    uintptr_t   size;
    uint32_t    sig;
    uint32_t    imguivers;
    const char* out_name;
    const char* out_build;
    void*       wnd_nofilter;
    void*       combat;
    void*       imgui;
    void*       options_tab;
    void*       combat_local;
    void*       wnd_filter;
    void*       options_windows;
};
