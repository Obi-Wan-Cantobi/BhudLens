#include "IpcClient.h"
#include "Version.h"

#include <atomic>
#include <cstdio>
#include <cstring>
#include <type_traits>
#include <utility>

namespace bhudlens {

    template <typename T>
    static T Load(T& field) {
        return std::atomic_ref<T>(field).load(std::memory_order_acquire);
    }

    template <typename T>
    static void Store(T& field, std::type_identity_t<T> value) {
        std::atomic_ref<T>(field).store(value, std::memory_order_release);
    }

    extern "C" IMAGE_DOS_HEADER __ImageBase;

    // Changes with every link, so the module can tell whether the build it installed is the one running.
    static uint32_t GetBuildStamp() {
        auto base    = reinterpret_cast<const uint8_t*>(&__ImageBase);
        auto headers = reinterpret_cast<const IMAGE_NT_HEADERS*>(base + __ImageBase.e_lfanew);
        return headers->FileHeader.TimeDateStamp;
    }

    static int64_t GetAdapterLuid(ID3D11Device* device) {
        ComPtr<IDXGIDevice>  dxgiDevice;
        ComPtr<IDXGIAdapter> adapter;
        DXGI_ADAPTER_DESC    desc{};

        if (FAILED(device->QueryInterface(IID_PPV_ARGS(&dxgiDevice)))) return 0;
        if (FAILED(dxgiDevice->GetAdapter(&adapter))) return 0;
        if (FAILED(adapter->GetDesc(&desc))) return 0;

        return (static_cast<int64_t>(desc.AdapterLuid.HighPart) << 32) | desc.AdapterLuid.LowPart;
    }

    bool IpcClient::Open(ID3D11Device* device, Host host) {
        _device = device;
        _device->GetImmediateContext(&_context);

        wchar_t name[64]{};
        swprintf_s(name, L"BhudLens.v%u.%lu", IPC_VERSION, GetCurrentProcessId());

        _mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, IPC_MAPPING_SIZE, name);
        if (_mapping == nullptr) return false;

        _block = static_cast<Block*>(MapViewOfFile(_mapping, FILE_MAP_ALL_ACCESS, 0, 0, IPC_MAPPING_SIZE));
        if (_block == nullptr) {
            CloseHandle(_mapping);
            _mapping = nullptr;
            return false;
        }

        Store(_block->Magic, IPC_MAGIC);
        Store(_block->Version, IPC_VERSION);
        Store(_block->Size, static_cast<uint32_t>(sizeof(Block)));
        Store(_block->AddonPid, static_cast<uint32_t>(GetCurrentProcessId()));
        Store(_block->AddonLuid, GetAdapterLuid(device));
        Store(_block->AddonHost, static_cast<uint32_t>(host));
        Store(_block->AddonVersion, BHUDLENS_VERSION_PACKED);
        Store(_block->AddonBuild, GetBuildStamp());
        Store(_block->AddonFlags, static_cast<uint32_t>(AF_ACTIVE));
        Store(_block->Reading[LAYER_UI], -1);
        Store(_block->Reading[LAYER_WORLD], -1);

        return true;
    }

    void IpcClient::Close() {
        for (uint32_t i = 0; i < LAYER_DEPTH; i++) {
            Release(static_cast<Layer>(i));
            _layers[i] = LayerState{};
        }

        InvalidateDepth();
        _depth = DepthRing{};

        if (_block != nullptr) {
            Store(_block->AddonFlags, 0u);
            Store(_block->AddonHeartbeat, 0ull);
            UnmapViewOfFile(_block);
            _block = nullptr;
        }

        if (_mapping != nullptr) {
            CloseHandle(_mapping);
            _mapping = nullptr;
        }

        _context.Reset();
        _device.Reset();
    }

    void IpcClient::Tick() {
        if (_block == nullptr) return;

        const uint64_t now = GetTickCount64();
        Store(_block->AddonHeartbeat, now);
        Store(_block->AddonFrames, Load(_block->AddonFrames) + 1);

        const uint64_t moduleBeat = Load(_block->ModuleHeartbeat);
        _moduleAlive = Load(_block->Version) == IPC_VERSION
                    && (Load(_block->ModuleFlags) & MF_ACTIVE) != 0
                    && moduleBeat != 0
                    && now - moduleBeat < STALE_MS;

        if (!_moduleAlive) {
            SetFlag(AF_COMPOSITING, false);
        }
    }

    bool IpcClient::IsWorldSplit() const {
        return _block != nullptr && _moduleAlive && (Load(_block->ModuleFlags) & MF_WORLD_SPLIT) != 0;
    }

    uint32_t IpcClient::WorldMoment() const {
        return _block != nullptr ? Load(_block->WorldMoment) : 0;
    }

    void IpcClient::SetFlag(AddonFlags flag, bool enabled) {
        if (_block == nullptr) return;

        auto           flags   = std::atomic_ref<uint32_t>(_block->AddonFlags);
        const uint32_t current = flags.load();
        const uint32_t next    = enabled ? (current | flag) : (current & ~static_cast<uint32_t>(flag));

        if (current != next) {
            flags.store(next);
        }
    }

    bool IpcClient::OpenTexture(SharedTexture& texture, uint64_t handle) {
        texture = SharedTexture{};
        texture.Handle = handle;

        if (handle == 0) return false;

        if (FAILED(_device->OpenSharedResource(reinterpret_cast<HANDLE>(handle), IID_PPV_ARGS(&texture.Texture)))) return false;
        if (FAILED(texture.Texture.As(&texture.Mutex))) return false;
        if (FAILED(_device->CreateShaderResourceView(texture.Texture.Get(), nullptr, &texture.View))) return false;

        return true;
    }

    ID3D11ShaderResourceView* IpcClient::HeldDepth(Layer layer) const {
        const LayerState& state = _layers[layer];
        if (state.Held < 0) return nullptr;

        const SharedSlot& slot = state.Slots[state.Held];
        return slot.DepthHeld ? slot.Depth.View.Get() : nullptr;
    }

    ID3D11ShaderResourceView* IpcClient::Acquire(Layer layer) {
        if (_block == nullptr || !_moduleAlive) return nullptr;

        Release(layer);

        LayerBlock& shared = _block->Layers[layer];
        if (Load(shared.Valid) == 0) return nullptr;

        LayerState& state = _layers[layer];

        const int32_t latest = Load(shared.Latest);
        if (latest < 0 || latest >= static_cast<int32_t>(RING_SIZE)) return nullptr;

        // Newest first, falling back to older slots the module is not writing to.
        int32_t order[RING_SIZE] = { latest, -1, -1 };
        int32_t count            = 1;
        for (int32_t i = 0; i < static_cast<int32_t>(RING_SIZE); i++) {
            if (i != latest) order[count++] = i;
        }
        if (Load(shared.Frames[order[1]]) < Load(shared.Frames[order[2]])) {
            std::swap(order[1], order[2]);
        }

        for (int32_t index : order) {
            const uint64_t handle = Load(shared.Handles[index]);
            if (handle == 0) continue;

            SharedSlot& slot = state.Slots[index];
            if (slot.Color.Handle != handle) {
                if (!OpenTexture(slot.Color, handle)) {
                    SetFlag(AF_GPU_FAILED, true);
                    continue;
                }
                SetFlag(AF_GPU_FAILED, false);
            }

            if (slot.Color.Mutex == nullptr) continue;

            if (slot.Color.Mutex->AcquireSync(0, 0) == S_OK) {
                state.Held = index;
                Store(_block->Reading[layer], index);

                // The slot's depth is optional; a frame without it falls back to the game's depth.
                const uint64_t depthHandle = Load(shared.DepthHandles[index]);
                if (slot.Depth.Handle != depthHandle) {
                    OpenTexture(slot.Depth, depthHandle);
                }

                slot.DepthHeld = slot.Depth.Mutex != nullptr && slot.Depth.Mutex->AcquireSync(0, 0) == S_OK;

                return slot.Color.View.Get();
            }
        }

        return nullptr;
    }

    void IpcClient::Release(Layer layer) {
        LayerState& state = _layers[layer];

        if (state.Held >= 0) {
            SharedSlot& slot = state.Slots[state.Held];
            if (slot.DepthHeld) {
                slot.Depth.Mutex->ReleaseSync(0);
                slot.DepthHeld = false;
            }
            if (slot.Color.Mutex != nullptr) {
                slot.Color.Mutex->ReleaseSync(0);
            }
            state.Held = -1;
        }

        if (_block != nullptr) {
            Store(_block->Reading[layer], -1);
        }
    }

    bool IpcClient::WantsDepth() const {
        return _block != nullptr && _moduleAlive && (Load(_block->ModuleFlags) & MF_OCCLUSION) != 0;
    }

    bool IpcClient::ReadCamera(Layer layer, float camera[CAMERA_FIELDS]) const {
        if (_block == nullptr) return false;

        const LayerBlock& shared = _block->Layers[layer];
        const int32_t     slot   = _layers[layer].Held >= 0 ? _layers[layer].Held : 0;

        std::atomic_thread_fence(std::memory_order_acquire);
        memcpy(camera, shared.Cameras[slot], sizeof(shared.Cameras[slot]));

        return camera[CAMERA_FOV] > 0.0f && camera[CAMERA_ASPECT] > 0.0f;
    }

    void IpcClient::InvalidateDepth() {
        if (_block == nullptr) return;

        Store(_block->Layers[LAYER_DEPTH].Valid, 0u);
        SetFlag(AF_DEPTH, false);
    }

    bool IpcClient::EnsureDepthRing(UINT width, UINT height, DXGI_FORMAT format) {
        if (_depth.Textures[0] != nullptr && _depth.Width == width && _depth.Height == height && _depth.Format == format) return true;

        LayerBlock& shared = _block->Layers[LAYER_DEPTH];
        Store(shared.Valid, 0u);
        Store(shared.Latest, -1);

        _depth = DepthRing{};

        D3D11_TEXTURE2D_DESC desc{};
        desc.Width            = width;
        desc.Height           = height;
        desc.MipLevels        = 1;
        desc.ArraySize        = 1;
        desc.Format           = format;
        desc.SampleDesc.Count = 1;
        desc.Usage            = D3D11_USAGE_DEFAULT;
        desc.BindFlags        = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
        desc.MiscFlags        = D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX;

        for (uint32_t i = 0; i < RING_SIZE; i++) {
            ComPtr<IDXGIResource> resource;
            HANDLE                handle = nullptr;

            if (FAILED(_device->CreateTexture2D(&desc, nullptr, &_depth.Textures[i]))
             || FAILED(_depth.Textures[i].As(&_depth.Mutexes[i]))
             || FAILED(_depth.Textures[i].As(&resource))
             || FAILED(resource->GetSharedHandle(&handle))) {
                _depth = DepthRing{};
                return false;
            }

            Store(shared.Handles[i], static_cast<uint64_t>(reinterpret_cast<uintptr_t>(handle)));
            Store(shared.Frames[i], 0ull);
        }

        _depth.Width  = width;
        _depth.Height = height;
        _depth.Format = format;

        Store(shared.Width, static_cast<uint32_t>(width));
        Store(shared.Height, static_cast<uint32_t>(height));
        Store(shared.Format, static_cast<uint32_t>(format));

        return true;
    }

    void IpcClient::PublishDepth(ID3D11DeviceContext* context, ID3D11ShaderResourceView* depth, const float camera[CAMERA_FIELDS]) {
        if (_block == nullptr || depth == nullptr) return;

        ComPtr<ID3D11Resource>  resource;
        ComPtr<ID3D11Texture2D> texture;
        depth->GetResource(&resource);
        if (resource == nullptr || FAILED(resource.As(&texture))) return;

        D3D11_TEXTURE2D_DESC            textureDesc{};
        D3D11_SHADER_RESOURCE_VIEW_DESC viewDesc{};
        texture->GetDesc(&textureDesc);
        depth->GetDesc(&viewDesc);

        if (textureDesc.SampleDesc.Count != 1) return;
        if (!EnsureDepthRing(textureDesc.Width, textureDesc.Height, viewDesc.Format)) return;

        LayerBlock&   shared  = _block->Layers[LAYER_DEPTH];
        const int32_t latest  = Load(shared.Latest);
        const int32_t reading = Load(_block->Reading[LAYER_DEPTH]);

        for (int32_t step = 1; step <= static_cast<int32_t>(RING_SIZE); step++) {
            const int32_t index = ((latest < 0 ? 0 : latest) + step) % static_cast<int32_t>(RING_SIZE);

            if (index == reading) continue;
            if (_depth.Mutexes[index]->AcquireSync(0, 0) != S_OK) continue;

            context->CopySubresourceRegion(_depth.Textures[index].Get(), 0, 0, 0, 0, texture.Get(), 0, nullptr);
            _depth.Mutexes[index]->ReleaseSync(0);

            _depth.Frame++;

            memcpy(shared.Cameras[index], camera, sizeof(shared.Cameras[index]));
            std::atomic_thread_fence(std::memory_order_release);

            Store(shared.Frames[index], _depth.Frame);
            Store(shared.Frame, _depth.Frame);
            Store(shared.Latest, index);
            Store(shared.Valid, 1u);

            SetFlag(AF_DEPTH, true);
            return;
        }
    }

    void IpcClient::PublishRealTime(const RealTimeBlock& realTime) {
        if (_block == nullptr) return;

        RealTimeBlock& shared   = _block->RealTime;
        const uint64_t sequence = Load(shared.Sequence);

        Store(shared.Sequence, sequence + 1);
        std::atomic_thread_fence(std::memory_order_release);

        memcpy(reinterpret_cast<uint8_t*>(&shared) + sizeof(uint64_t), reinterpret_cast<const uint8_t*>(&realTime) + sizeof(uint64_t), sizeof(RealTimeBlock) - sizeof(uint64_t));

        std::atomic_thread_fence(std::memory_order_release);
        Store(shared.Sequence, sequence + 2);
    }

    void IpcClient::InvalidateRealTime() {
        if (_block == nullptr || Load(_block->RealTime.Valid) == 0) return;

        RealTimeBlock invalid{};
        PublishRealTime(invalid);
    }

}
