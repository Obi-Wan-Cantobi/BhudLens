#include "Addon.h"

#include <cstdarg>
#include <cstdio>

namespace bhudlens {

    constexpr int32_t  GOOD_RENDER_ORDER = 900;
    constexpr uint64_t COMPOSITING_MS    = 250;
    constexpr uint64_t RTAPI_LOOKUP_MS   = 1000;

    Addon& Addon::Instance() {
        static Addon instance;
        return instance;
    }

    void Addon::Log(const char* format, ...) {
        if (_log == nullptr) return;

        char    buffer[512];
        va_list args;
        va_start(args, format);
        vsnprintf(buffer, sizeof(buffer), format, args);
        va_end(args);

        _log(buffer);
    }

    // Nexus calls Load from its loader thread while the game may still be creating its resources, so Load only records
    // the swapchain; everything touching D3D happens in the first render callback, on the render thread.
    bool Addon::Load(void* swapChain, LogCallback log) {
        if (swapChain == nullptr) return false;

        _log = log;
        _failed.store(false);
        _pendingSwapChain.store(swapChain);

        Log("Loaded; starting on the first frame.");

        return true;
    }

    bool Addon::Initialize() {
        if (_failed.load()) return false;

        void* swapChain = _pendingSwapChain.load();
        if (swapChain == nullptr) return false;

        // Another copy of the DLL under another file name may already be active in this process.
        wchar_t guardName[64]{};
        swprintf_s(guardName, L"Local\\BhudLens.Addon.%lu", GetCurrentProcessId());
        _guard = CreateMutexW(nullptr, FALSE, guardName);
        if (_guard == nullptr || GetLastError() == ERROR_ALREADY_EXISTS) {
            Log("Another copy of BhudLens is already active. This copy will stay inactive.");
            if (_guard != nullptr) CloseHandle(_guard);
            _guard = nullptr;
            _failed.store(true);
            return false;
        }

        if (FAILED(static_cast<IUnknown*>(swapChain)->QueryInterface(IID_PPV_ARGS(&_swapChain)))
         || FAILED(_swapChain->GetDevice(IID_PPV_ARGS(&_device)))) {
            Log("BhudLens requires the DirectX 11 swapchain.");
            Teardown();
            _failed.store(true);
            return false;
        }

        _device->GetImmediateContext(&_context);

        if (!_compositor.Initialize(_device.Get())) {
            Log("Failed to create compositor resources.");
            Teardown();
            _failed.store(true);
            return false;
        }

        if (!_ipc.Open(_device.Get(), HOST_NEXUS)) {
            Log("Failed to open the BhudLens shared block.");
            Teardown();
            _failed.store(true);
            return false;
        }

        _goodRender = good_render::open();
        if (_goodRender.block != nullptr) {
            _goodRenderSlot = good_render::subscribe(*_goodRender.block, &Addon::OnMoment, GOOD_RENDER_ORDER);
        }

        _loaded.store(true);
        Log("Initialized.");

        return true;
    }

    void Addon::Unload() {
        _pendingSwapChain.store(nullptr);
        _failed.store(false);

        Teardown();
    }

    void Addon::Teardown() {
        _loaded.store(false);

        if (_goodRenderSlot != nullptr) {
            good_render::unsubscribe(*_goodRenderSlot);
            _goodRenderSlot = nullptr;
        }
        good_render::close(_goodRender);

        _realTime = nullptr;

        _ipc.Close();
        _compositor.Shutdown();

        _context.Reset();
        _device.Reset();
        _swapChain.Reset();

        if (_guard != nullptr) {
            CloseHandle(_guard);
            _guard = nullptr;
        }
    }

    void Addon::OnMoment(const good_render::Moment* moment) {
        Addon& addon = Instance();
        if (addon._loaded.load()) {
            addon.HandleMoment(moment);
        }
    }

    void Addon::HandleMoment(const good_render::Moment* moment) {
        if (moment == nullptr) return;

        if (moment->moment == good_render::MOMENT_WORLD_FINISHED) {
            UpdateDepthUv(moment);
            PublishDepth(moment);
        }

        if (moment->moment != _ipc.WorldMoment()) return;

        _lastWorldMoment.store(GetTickCount64());

        if (!_ipc.IsWorldSplit()) return;

        if (DrawLayer(LAYER_WORLD, moment->context, nullptr, moment->width, moment->height, moment)) {
            _worldDrawn.store(true);
        }
    }

    // At WORLD_FINISHED the bound target is the scene. If the depth texture is allocated larger, only part of it is used.
    void Addon::UpdateDepthUv(const good_render::Moment* moment) {
        if (moment->linear_depth == nullptr || moment->width == 0 || moment->height == 0) return;

        ComPtr<ID3D11Resource>  resource;
        ComPtr<ID3D11Texture2D> texture;
        moment->linear_depth->GetResource(&resource);
        if (resource == nullptr || FAILED(resource.As(&texture))) return;

        D3D11_TEXTURE2D_DESC desc{};
        texture->GetDesc(&desc);

        _depthUv[0] = desc.Width  > moment->width  ? static_cast<float>(moment->width)  / desc.Width  : 1.0f;
        _depthUv[1] = desc.Height > moment->height ? static_cast<float>(moment->height) / desc.Height : 1.0f;
    }

    void Addon::PublishDepth(const good_render::Moment* moment) {
        if (!_ipc.WantsDepth() || moment->linear_depth == nullptr || moment->camera == nullptr) return;

        const good_render::Camera* camera = moment->camera;

        float fields[CAMERA_FIELDS]{};
        for (int i = 0; i < 3; i++) {
            fields[CAMERA_FRONT    + i] = camera->front[i];
            fields[CAMERA_UP       + i] = camera->up[i];
            fields[CAMERA_POSITION + i] = camera->position[i];
        }
        fields[CAMERA_FOV]    = camera->fov;
        fields[CAMERA_ASPECT] = camera->aspect;
        fields[CAMERA_Z_FAR]  = moment->z_far;

        fields[CAMERA_VIEWPORT]     = static_cast<float>(moment->width);
        fields[CAMERA_VIEWPORT + 1] = static_cast<float>(moment->height);

        _ipc.PublishDepth(moment->context, moment->linear_depth, fields);
        _lastDepth.store(GetTickCount64());
    }

    bool Addon::DrawLayer(Layer layer, ID3D11DeviceContext* context, ID3D11RenderTargetView* target, UINT width, UINT height, const good_render::Moment* moment) {
        ID3D11ShaderResourceView* view = _ipc.Acquire(layer);
        if (view == nullptr) return false;

        Reprojection reprojection{};
        float        source[CAMERA_FIELDS]{};
        bool         reproject = moment != nullptr
                              && moment->camera != nullptr
                              && _ipc.ReadCamera(layer, source);

        if (reproject) {
            const good_render::Camera* current = moment->camera;

            reprojection.Current    = CameraBasis::FromCamera(current->position, current->front, current->up, current->fov, current->aspect);
            reprojection.Source     = CameraBasis::FromCamera(&source[CAMERA_POSITION], &source[CAMERA_FRONT], &source[CAMERA_UP], source[CAMERA_FOV], source[CAMERA_ASPECT]);
            reprojection.SceneDepth   = _compositor.NearestDepth(context, moment->linear_depth, _depthUv);
            reprojection.ContentDepth = _ipc.HeldDepth(layer);
            reprojection.ZFar       = moment->z_far;
            reprojection.DepthUv[0] = 1.0f;
            reprojection.DepthUv[1] = 1.0f;
        }

        if (reproject && reprojection.ContentDepth != nullptr) {
            _compositor.DrawWarped(context, view, reprojection.ContentDepth, width, height, 1.0f, reprojection);
        } else {
            _compositor.Draw(context, view, target, width, height, 1.0f, reproject ? &reprojection : nullptr);
        }
        _ipc.Release(layer);

        return true;
    }

    // RTAPI is a Nexus addon that may load or unload at any time. It zeroes GameBuild when it unloads.
    void Addon::PollRealTime() {
        const uint64_t now = GetTickCount64();

        if (_realTime == nullptr && _dataLinkGet != nullptr && now - _lastRealTimeLookup >= RTAPI_LOOKUP_MS) {
            _lastRealTimeLookup = now;
            _realTime           = static_cast<const RTAPI::RealTimeData*>(_dataLinkGet(DL_RTAPI));
        }

        if (_realTime == nullptr || _realTime->GameBuild == 0) {
            _ipc.InvalidateRealTime();
            return;
        }

        RealTimeBlock realTime{};
        realTime.Updated        = now;
        realTime.Valid          = 1;
        realTime.GameState      = static_cast<uint32_t>(_realTime->GameState);
        realTime.MapId          = _realTime->MapID;
        realTime.IsActionCamera = _realTime->IsActionCamera;
        realTime.CameraFov      = _realTime->CameraFOV;

        for (int i = 0; i < 3; i++) {
            realTime.CameraPosition[i]    = _realTime->CameraPosition[i];
            realTime.CameraFacing[i]      = _realTime->CameraFacing[i];
            realTime.CharacterPosition[i] = _realTime->CharacterPosition[i];
            realTime.CharacterFacing[i]   = _realTime->CharacterFacing[i];
        }

        _ipc.PublishRealTime(realTime);
    }

    void Addon::Render() {
        if (!_loaded.load() && !Initialize()) return;

        _ipc.Tick();

        PollRealTime();

        const uint64_t now        = GetTickCount64();
        const bool     goodRender = _goodRender.block != nullptr
                                 && good_render::served(*_goodRender.block)
                                 && now - _lastWorldMoment.load() < COMPOSITING_MS;

        _ipc.SetFlag(AF_GOOD_RENDER, goodRender);

        if (now - _lastDepth.load() >= COMPOSITING_MS) {
            _ipc.InvalidateDepth();
        }

        const bool worldDrawn = _worldDrawn.exchange(false);

        if (!_ipc.IsModuleAlive()) return;

        ComPtr<ID3D11Texture2D> backBuffer;
        if (FAILED(_swapChain->GetBuffer(0, IID_PPV_ARGS(&backBuffer)))) return;

        D3D11_TEXTURE2D_DESC desc{};
        backBuffer->GetDesc(&desc);

        ComPtr<ID3D11RenderTargetView> target;
        if (FAILED(_device->CreateRenderTargetView(backBuffer.Get(), nullptr, &target))) return;

        if (_ipc.IsWorldSplit() && !worldDrawn) {
            DrawLayer(LAYER_WORLD, _context.Get(), target.Get(), desc.Width, desc.Height);
        }

        if (DrawLayer(LAYER_UI, _context.Get(), target.Get(), desc.Width, desc.Height)) {
            _lastUiDraw = now;
        }

        _ipc.SetFlag(AF_COMPOSITING, now - _lastUiDraw < COMPOSITING_MS);
    }

}
