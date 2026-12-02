#pragma once

#include <d3d11.h>

namespace bhudlens {

    class StateBackup {
    public:
        explicit StateBackup(ID3D11DeviceContext* context);
        ~StateBackup();

        StateBackup(const StateBackup&)            = delete;
        StateBackup& operator=(const StateBackup&) = delete;

    private:
        ID3D11DeviceContext* _context;

        UINT           _scissorCount  = D3D11_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE;
        UINT           _viewportCount = D3D11_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE;
        D3D11_RECT     _scissors[D3D11_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE]{};
        D3D11_VIEWPORT _viewports[D3D11_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE]{};

        ID3D11RasterizerState*   _rasterizer   = nullptr;
        ID3D11BlendState*        _blend        = nullptr;
        FLOAT                    _blendFactor[4]{};
        UINT                     _sampleMask   = 0;
        ID3D11DepthStencilState* _depthStencil = nullptr;
        UINT                     _stencilRef   = 0;

        ID3D11RenderTargetView* _renderTargets[D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT]{};
        ID3D11DepthStencilView* _depthStencilView = nullptr;

        ID3D11ShaderResourceView* _psResources[3]{};
        ID3D11SamplerState*       _psSamplers[2]{};
        ID3D11Buffer*             _psConstant = nullptr;
        ID3D11ShaderResourceView* _vsResources[3]{};
        ID3D11Buffer*             _vsConstant = nullptr;

        ID3D11PixelShader*    _ps = nullptr;
        ID3D11VertexShader*   _vs = nullptr;
        ID3D11GeometryShader* _gs = nullptr;
        ID3D11HullShader*     _hs = nullptr;
        ID3D11DomainShader*   _ds = nullptr;

        ID3D11ClassInstance* _psInstances[256]{};
        ID3D11ClassInstance* _vsInstances[256]{};
        ID3D11ClassInstance* _gsInstances[256]{};
        UINT                 _psInstanceCount = 256;
        UINT                 _vsInstanceCount = 256;
        UINT                 _gsInstanceCount = 256;

        D3D11_PRIMITIVE_TOPOLOGY _topology     = D3D11_PRIMITIVE_TOPOLOGY_UNDEFINED;
        ID3D11Buffer*            _indexBuffer  = nullptr;
        DXGI_FORMAT              _indexFormat  = DXGI_FORMAT_UNKNOWN;
        UINT                     _indexOffset  = 0;
        ID3D11Buffer*            _vertexBuffer = nullptr;
        UINT                     _vertexStride = 0;
        UINT                     _vertexOffset = 0;
        ID3D11InputLayout*       _inputLayout  = nullptr;
    };

}
