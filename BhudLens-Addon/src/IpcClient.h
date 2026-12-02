#pragma once

#include "bhudlens_ipc.h"

#include <d3d11.h>
#include <dxgi.h>
#include <wrl/client.h>

namespace bhudlens {

    using Microsoft::WRL::ComPtr;

    class IpcClient {
    public:
        bool Open(ID3D11Device* device, Host host);
        void Close();

        void Tick();

        bool IsModuleAlive() const { return _moduleAlive; }
        bool IsWorldSplit() const;
        uint32_t WorldMoment() const;

        ID3D11ShaderResourceView* Acquire(Layer layer);
        void Release(Layer layer);

        ID3D11ShaderResourceView* HeldDepth(Layer layer) const;

        void SetFlag(AddonFlags flag, bool enabled);

        bool WantsDepth() const;
        void PublishDepth(ID3D11DeviceContext* context, ID3D11ShaderResourceView* depth, const float camera[CAMERA_FIELDS]);
        void InvalidateDepth();

        bool ReadCamera(Layer layer, float camera[CAMERA_FIELDS]) const;

        void PublishRealTime(const RealTimeBlock& realTime);
        void InvalidateRealTime();

    private:
        struct SharedTexture {
            uint64_t                         Handle = 0;
            ComPtr<ID3D11Texture2D>          Texture;
            ComPtr<IDXGIKeyedMutex>          Mutex;
            ComPtr<ID3D11ShaderResourceView> View;
        };

        struct SharedSlot {
            SharedTexture Color;
            SharedTexture Depth;
            bool          DepthHeld = false;
        };

        struct LayerState {
            SharedSlot Slots[RING_SIZE];
            int32_t    Held = -1;
        };

        struct DepthRing {
            ComPtr<ID3D11Texture2D> Textures[RING_SIZE];
            ComPtr<IDXGIKeyedMutex> Mutexes[RING_SIZE];
            UINT                    Width  = 0;
            UINT                    Height = 0;
            DXGI_FORMAT             Format = DXGI_FORMAT_UNKNOWN;
            uint64_t                Frame  = 0;
        };

        bool EnsureDepthRing(UINT width, UINT height, DXGI_FORMAT format);
        bool OpenTexture(SharedTexture& texture, uint64_t handle);

        ComPtr<ID3D11Device>        _device;
        ComPtr<ID3D11DeviceContext> _context;

        HANDLE _mapping = nullptr;
        Block* _block   = nullptr;

        LayerState _layers[LAYER_COUNT];
        DepthRing  _depth;
        bool       _moduleAlive = false;
    };

}
