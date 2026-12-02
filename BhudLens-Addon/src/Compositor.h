#pragma once

#include <d3d11.h>
#include <wrl/client.h>

namespace bhudlens {

    using Microsoft::WRL::ComPtr;

    struct CameraBasis {
        float Position[3];
        float Right[3];
        float Up[3];
        float Front[3];
        float TanX;
        float TanY;

        static CameraBasis FromCamera(const float position[3], const float front[3], const float up[3], float fov, float aspect);
    };

    struct Reprojection {
        CameraBasis               Current;
        CameraBasis               Source;
        ID3D11ShaderResourceView* SceneDepth;
        ID3D11ShaderResourceView* ContentDepth;
        float                     ZFar;
        float                     DepthUv[2];
    };

    class Compositor {
    public:
        bool Initialize(ID3D11Device* device);
        void Shutdown();

        void Draw(ID3D11DeviceContext* context, ID3D11ShaderResourceView* layer, ID3D11RenderTargetView* target, UINT width, UINT height, float opacity, const Reprojection* reprojection = nullptr);

        void DrawWarped(ID3D11DeviceContext* context, ID3D11ShaderResourceView* layer, ID3D11ShaderResourceView* contentDepth, UINT width, UINT height, float opacity, const Reprojection& reprojection);

        ID3D11ShaderResourceView* NearestDepth(ID3D11DeviceContext* context, ID3D11ShaderResourceView* sceneDepth, const float depthUv[2]);

    private:
        ComPtr<ID3D11VertexShader>      _vertexShader;
        ComPtr<ID3D11PixelShader>       _pixelShader;
        ComPtr<ID3D11BlendState>        _blendState;
        ComPtr<ID3D11RasterizerState>   _rasterizerState;
        ComPtr<ID3D11DepthStencilState> _depthStencilState;
        ComPtr<ID3D11SamplerState>      _pointSampler;
        ComPtr<ID3D11SamplerState>      _linearSampler;
        ComPtr<ID3D11Buffer>            _constants;

        struct DepthTarget {
            ComPtr<ID3D11Texture2D>          Texture;
            ComPtr<ID3D11RenderTargetView>   Target;
            ComPtr<ID3D11ShaderResourceView> View;
        };

        bool EnsureNearestTargets(UINT width, UINT height);
        void DrawFullscreen(ID3D11DeviceContext* context, ID3D11PixelShader* shader, ID3D11ShaderResourceView* input, const DepthTarget& output, const float depthUv[2]);

        bool EnsureWarpIndices(UINT columns, UINT rows);
        bool WriteConstants(ID3D11DeviceContext* context, float opacity, const Reprojection* reprojection);

        ComPtr<ID3D11VertexShader> _warpVertexShader;
        ComPtr<ID3D11PixelShader>  _warpPixelShader;
        ComPtr<ID3D11Buffer>       _warpIndices;
        UINT                       _warpColumns    = 0;
        UINT                       _warpRows       = 0;
        UINT                       _warpIndexCount = 0;

        ComPtr<ID3D11Device>      _device;
        ComPtr<ID3D11PixelShader> _nearestBlockShader;
        ComPtr<ID3D11PixelShader> _nearestSpreadShader;
        DepthTarget               _nearestTargets[2];
        UINT                      _nearestWidth  = 0;
        UINT                      _nearestHeight = 0;
    };

}
