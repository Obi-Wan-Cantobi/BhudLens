#pragma once

#include "Compositor.h"
#include "IpcClient.h"

#include "thirdparty/good_render.h"
#include "thirdparty/RTAPI.hpp"

#include <atomic>
#include <d3d11.h>
#include <dxgi.h>
#include <wrl/client.h>

namespace bhudlens {

    using Microsoft::WRL::ComPtr;
    using LogCallback  = void (*)(const char* message);
    using DataLinkGet  = void* (*)(const char* identifier);

    class Addon {
    public:
        static Addon& Instance();

        bool Load(void* swapChain, LogCallback log);
        void Unload();

        void Render();

        void SetDataLinkGetter(DataLinkGet dataLinkGet) { _dataLinkGet = dataLinkGet; }

        void Log(const char* format, ...);

    private:
        static void OnMoment(const good_render::Moment* moment);

        bool Initialize();
        void Teardown();

        void HandleMoment(const good_render::Moment* moment);
        void PollRealTime();
        void UpdateDepthUv(const good_render::Moment* moment);
        void PublishDepth(const good_render::Moment* moment);
        bool DrawLayer(Layer layer, ID3D11DeviceContext* context, ID3D11RenderTargetView* target, UINT width, UINT height, const good_render::Moment* moment = nullptr);

        std::atomic<bool>  _loaded{ false };
        std::atomic<bool>  _failed{ false };
        std::atomic<void*> _pendingSwapChain{ nullptr };
        LogCallback        _log   = nullptr;
        HANDLE             _guard = nullptr;

        ComPtr<IDXGISwapChain>      _swapChain;
        ComPtr<ID3D11Device>        _device;
        ComPtr<ID3D11DeviceContext> _context;

        Compositor _compositor;
        IpcClient  _ipc;

        good_render::Link  _goodRender;
        good_render::Slot* _goodRenderSlot = nullptr;

        std::atomic<bool>     _worldDrawn{ false };
        std::atomic<uint64_t> _lastWorldMoment{ 0 };
        std::atomic<uint64_t> _lastDepth{ 0 };
        uint64_t              _lastUiDraw = 0;
        float                 _depthUv[2] = { 1.0f, 1.0f };

        DataLinkGet               _dataLinkGet      = nullptr;
        const RTAPI::RealTimeData* _realTime         = nullptr;
        uint64_t                  _lastRealTimeLookup = 0;
    };

}
