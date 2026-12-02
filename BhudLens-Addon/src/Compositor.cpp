#include "Compositor.h"
#include "StateBackup.h"

#include "CompositeVS.h"
#include "CompositePS.h"
#include "CompositePSNearestBlock.h"
#include "CompositePSNearestSpread.h"
#include "CompositeVSWarp.h"
#include "CompositePSWarp.h"

#include <vector>

#include <cmath>

namespace bhudlens {

    struct CompositeConstants {
        float    Opacity;
        uint32_t Reproject;
        float    ZFar;
        uint32_t HasDepth;

        float CurrentRight[4];
        float CurrentUp[4];
        float CurrentFront[4];
        float CurrentTan[4];

        float SourceRight[4];
        float SourceUp[4];
        float SourceFront[4];
        float SourceTan[4];

        float SourceOffset[4];
        float DepthUv[4];

    };

    constexpr UINT WARP_CELL = 4;

    static void Cross(const float a[3], const float b[3], float out[3]) {
        out[0] = a[1] * b[2] - a[2] * b[1];
        out[1] = a[2] * b[0] - a[0] * b[2];
        out[2] = a[0] * b[1] - a[1] * b[0];
    }

    static void Copy3(const float source[3], float destination[4]) {
        destination[0] = source[0];
        destination[1] = source[1];
        destination[2] = source[2];
        destination[3] = 0.0f;
    }

    static void WriteBasis(const CameraBasis& basis, float right[4], float up[4], float front[4], float tan[4]) {
        Copy3(basis.Right, right);
        Copy3(basis.Up,    up);
        Copy3(basis.Front, front);

        tan[0] = basis.TanX;
        tan[1] = basis.TanY;
        tan[2] = 0.0f;
        tan[3] = 0.0f;
    }

    static void Normalize(float v[3]) {
        const float length = std::sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        if (length <= 1e-6f) return;

        v[0] /= length;
        v[1] /= length;
        v[2] /= length;
    }

    // The up vector given is the one handed to lookAt, which need not be perpendicular to front, so the screen's
    // axes are rebuilt from it the way lookAt does.
    CameraBasis CameraBasis::FromCamera(const float position[3], const float front[3], const float up[3], float fov, float aspect) {
        CameraBasis basis{};

        for (int i = 0; i < 3; i++) {
            basis.Position[i] = position[i];
            basis.Front[i]    = front[i];
        }

        Normalize(basis.Front);
        Cross(up, basis.Front, basis.Right);
        Normalize(basis.Right);
        Cross(basis.Front, basis.Right, basis.Up);

        basis.TanY = std::tan(fov * 0.5f);
        basis.TanX = basis.TanY * aspect;

        return basis;
    }

    bool Compositor::Initialize(ID3D11Device* device) {
        if (FAILED(device->CreateVertexShader(g_CompositeVS, sizeof(g_CompositeVS), nullptr, &_vertexShader))) return false;
        if (FAILED(device->CreatePixelShader(g_CompositePS, sizeof(g_CompositePS), nullptr, &_pixelShader))) return false;
        if (FAILED(device->CreatePixelShader(g_CompositePSNearestBlock, sizeof(g_CompositePSNearestBlock), nullptr, &_nearestBlockShader))) return false;
        if (FAILED(device->CreatePixelShader(g_CompositePSNearestSpread, sizeof(g_CompositePSNearestSpread), nullptr, &_nearestSpreadShader))) return false;
        if (FAILED(device->CreateVertexShader(g_CompositeVSWarp, sizeof(g_CompositeVSWarp), nullptr, &_warpVertexShader))) return false;
        if (FAILED(device->CreatePixelShader(g_CompositePSWarp, sizeof(g_CompositePSWarp), nullptr, &_warpPixelShader))) return false;

        _device = device;

        // Blish frames are premultiplied. Alpha is never written: the game uses it as a per-pixel tag.
        D3D11_BLEND_DESC blendDesc{};
        blendDesc.RenderTarget[0].BlendEnable           = TRUE;
        blendDesc.RenderTarget[0].SrcBlend              = D3D11_BLEND_ONE;
        blendDesc.RenderTarget[0].DestBlend             = D3D11_BLEND_INV_SRC_ALPHA;
        blendDesc.RenderTarget[0].BlendOp               = D3D11_BLEND_OP_ADD;
        blendDesc.RenderTarget[0].SrcBlendAlpha         = D3D11_BLEND_ZERO;
        blendDesc.RenderTarget[0].DestBlendAlpha        = D3D11_BLEND_ONE;
        blendDesc.RenderTarget[0].BlendOpAlpha          = D3D11_BLEND_OP_ADD;
        blendDesc.RenderTarget[0].RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_RED | D3D11_COLOR_WRITE_ENABLE_GREEN | D3D11_COLOR_WRITE_ENABLE_BLUE;
        if (FAILED(device->CreateBlendState(&blendDesc, &_blendState))) return false;

        D3D11_RASTERIZER_DESC rasterizerDesc{};
        rasterizerDesc.FillMode        = D3D11_FILL_SOLID;
        rasterizerDesc.CullMode        = D3D11_CULL_NONE;
        rasterizerDesc.DepthClipEnable = TRUE;
        if (FAILED(device->CreateRasterizerState(&rasterizerDesc, &_rasterizerState))) return false;

        D3D11_DEPTH_STENCIL_DESC depthDesc{};
        depthDesc.DepthEnable    = FALSE;
        depthDesc.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ZERO;
        depthDesc.DepthFunc      = D3D11_COMPARISON_ALWAYS;
        depthDesc.StencilEnable  = FALSE;
        if (FAILED(device->CreateDepthStencilState(&depthDesc, &_depthStencilState))) return false;

        D3D11_SAMPLER_DESC samplerDesc{};
        samplerDesc.Filter         = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
        samplerDesc.AddressU       = D3D11_TEXTURE_ADDRESS_CLAMP;
        samplerDesc.AddressV       = D3D11_TEXTURE_ADDRESS_CLAMP;
        samplerDesc.AddressW       = D3D11_TEXTURE_ADDRESS_CLAMP;
        samplerDesc.ComparisonFunc = D3D11_COMPARISON_NEVER;
        samplerDesc.MaxLOD         = D3D11_FLOAT32_MAX;
        if (FAILED(device->CreateSamplerState(&samplerDesc, &_linearSampler))) return false;

        samplerDesc.Filter = D3D11_FILTER_MIN_MAG_MIP_POINT;
        if (FAILED(device->CreateSamplerState(&samplerDesc, &_pointSampler))) return false;

        D3D11_BUFFER_DESC bufferDesc{};
        bufferDesc.ByteWidth      = sizeof(CompositeConstants);
        bufferDesc.Usage          = D3D11_USAGE_DYNAMIC;
        bufferDesc.BindFlags      = D3D11_BIND_CONSTANT_BUFFER;
        bufferDesc.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
        if (FAILED(device->CreateBuffer(&bufferDesc, nullptr, &_constants))) return false;

        return true;
    }

    void Compositor::Shutdown() {
        _vertexShader.Reset();
        _pixelShader.Reset();
        _nearestBlockShader.Reset();
        _nearestSpreadShader.Reset();
        _warpVertexShader.Reset();
        _warpPixelShader.Reset();
        _warpIndices.Reset();
        _warpColumns    = 0;
        _warpRows       = 0;
        _warpIndexCount = 0;
        _nearestTargets[0] = DepthTarget{};
        _nearestTargets[1] = DepthTarget{};
        _nearestWidth      = 0;
        _nearestHeight     = 0;
        _device.Reset();
        _blendState.Reset();
        _rasterizerState.Reset();
        _depthStencilState.Reset();
        _pointSampler.Reset();
        _linearSampler.Reset();
        _constants.Reset();
    }

    void Compositor::Draw(ID3D11DeviceContext* context, ID3D11ShaderResourceView* layer, ID3D11RenderTargetView* target, UINT width, UINT height, float opacity, const Reprojection* reprojection) {
        if (layer == nullptr || _pixelShader == nullptr || width == 0 || height == 0) return;

        StateBackup backup(context);

        if (!WriteConstants(context, opacity, reprojection)) return;

        if (target != nullptr) {
            context->OMSetRenderTargets(1, &target, nullptr);
        }

        D3D11_VIEWPORT viewport{ 0.0f, 0.0f, static_cast<float>(width), static_cast<float>(height), 0.0f, 1.0f };
        context->RSSetViewports(1, &viewport);
        context->RSSetState(_rasterizerState.Get());

        const float blendFactor[4] = { 0, 0, 0, 0 };
        context->OMSetBlendState(_blendState.Get(), blendFactor, 0xFFFFFFFF);
        context->OMSetDepthStencilState(_depthStencilState.Get(), 0);

        context->IASetInputLayout(nullptr);
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->IASetIndexBuffer(nullptr, DXGI_FORMAT_UNKNOWN, 0);
        ID3D11Buffer* noBuffer = nullptr;
        UINT          zero     = 0;
        context->IASetVertexBuffers(0, 1, &noBuffer, &zero, &zero);

        context->VSSetShader(_vertexShader.Get(), nullptr, 0);
        context->GSSetShader(nullptr, nullptr, 0);
        context->HSSetShader(nullptr, nullptr, 0);
        context->DSSetShader(nullptr, nullptr, 0);
        context->PSSetShader(_pixelShader.Get(), nullptr, 0);
        ID3D11ShaderResourceView* resources[3] = {
            layer,
            reprojection != nullptr ? reprojection->SceneDepth   : nullptr,
            reprojection != nullptr ? reprojection->ContentDepth : nullptr
        };
        context->PSSetShaderResources(0, 3, resources);
        ID3D11SamplerState* samplers[2] = { _pointSampler.Get(), _linearSampler.Get() };
        context->PSSetSamplers(0, 2, samplers);
        context->PSSetConstantBuffers(0, 1, _constants.GetAddressOf());

        context->Draw(3, 0);

        ID3D11ShaderResourceView* noResources[3] = { nullptr, nullptr, nullptr };
        context->PSSetShaderResources(0, 3, noResources);
    }

    bool Compositor::EnsureNearestTargets(UINT width, UINT height) {
        if (_nearestTargets[0].View != nullptr && _nearestWidth == width && _nearestHeight == height) return true;

        D3D11_TEXTURE2D_DESC desc{};
        desc.Width            = width;
        desc.Height           = height;
        desc.MipLevels        = 1;
        desc.ArraySize        = 1;
        desc.Format           = DXGI_FORMAT_R32_FLOAT;
        desc.SampleDesc.Count = 1;
        desc.Usage            = D3D11_USAGE_DEFAULT;
        desc.BindFlags        = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;

        for (auto& target : _nearestTargets) {
            target = DepthTarget{};

            if (FAILED(_device->CreateTexture2D(&desc, nullptr, &target.Texture))
             || FAILED(_device->CreateRenderTargetView(target.Texture.Get(), nullptr, &target.Target))
             || FAILED(_device->CreateShaderResourceView(target.Texture.Get(), nullptr, &target.View))) {
                _nearestWidth = 0;
                return false;
            }
        }

        _nearestWidth  = width;
        _nearestHeight = height;

        return true;
    }

    ID3D11ShaderResourceView* Compositor::NearestDepth(ID3D11DeviceContext* context, ID3D11ShaderResourceView* sceneDepth, const float depthUv[2]) {
        if (sceneDepth == nullptr || _nearestBlockShader == nullptr) return nullptr;

        ComPtr<ID3D11Resource>  resource;
        ComPtr<ID3D11Texture2D> texture;
        sceneDepth->GetResource(&resource);
        if (resource == nullptr || FAILED(resource.As(&texture))) return nullptr;

        D3D11_TEXTURE2D_DESC desc{};
        texture->GetDesc(&desc);

        const UINT usedWidth  = static_cast<UINT>(desc.Width  * depthUv[0]);
        const UINT usedHeight = static_cast<UINT>(desc.Height * depthUv[1]);
        if (usedWidth == 0 || usedHeight == 0) return nullptr;

        constexpr UINT BLOCK = 8;
        if (!EnsureNearestTargets((usedWidth + BLOCK - 1) / BLOCK, (usedHeight + BLOCK - 1) / BLOCK)) return nullptr;

        StateBackup backup(context);

        const float fullUv[2] = { 1.0f, 1.0f };
        DrawFullscreen(context, _nearestBlockShader.Get(),  sceneDepth,                    _nearestTargets[0], depthUv);
        DrawFullscreen(context, _nearestSpreadShader.Get(), _nearestTargets[0].View.Get(), _nearestTargets[1], fullUv);

        return _nearestTargets[1].View.Get();
    }

    void Compositor::DrawFullscreen(ID3D11DeviceContext* context, ID3D11PixelShader* shader, ID3D11ShaderResourceView* input, const DepthTarget& output, const float depthUv[2]) {
        D3D11_MAPPED_SUBRESOURCE mapped;
        if (FAILED(context->Map(_constants.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &mapped))) return;

        auto constants = static_cast<CompositeConstants*>(mapped.pData);
        *constants = CompositeConstants{};
        constants->DepthUv[0] = depthUv[0];
        constants->DepthUv[1] = depthUv[1];

        context->Unmap(_constants.Get(), 0);

        ID3D11ShaderResourceView* noResources[2] = { nullptr, nullptr };
        context->PSSetShaderResources(0, 2, noResources);

        ID3D11RenderTargetView* target = output.Target.Get();
        context->OMSetRenderTargets(1, &target, nullptr);

        D3D11_VIEWPORT viewport{ 0.0f, 0.0f, static_cast<float>(_nearestWidth), static_cast<float>(_nearestHeight), 0.0f, 1.0f };
        context->RSSetViewports(1, &viewport);
        context->RSSetState(_rasterizerState.Get());
        context->OMSetBlendState(nullptr, nullptr, 0xFFFFFFFF);
        context->OMSetDepthStencilState(_depthStencilState.Get(), 0);

        context->IASetInputLayout(nullptr);
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);

        context->VSSetShader(_vertexShader.Get(), nullptr, 0);
        context->GSSetShader(nullptr, nullptr, 0);
        context->HSSetShader(nullptr, nullptr, 0);
        context->DSSetShader(nullptr, nullptr, 0);
        context->PSSetShader(shader, nullptr, 0);

        ID3D11ShaderResourceView* resources[2] = { nullptr, input };
        context->PSSetShaderResources(0, 2, resources);
        context->PSSetConstantBuffers(0, 1, _constants.GetAddressOf());

        context->Draw(3, 0);

        ID3D11RenderTargetView* noTarget = nullptr;
        context->OMSetRenderTargets(1, &noTarget, nullptr);
        context->PSSetShaderResources(0, 2, noResources);
    }

    bool Compositor::WriteConstants(ID3D11DeviceContext* context, float opacity, const Reprojection* reprojection) {
        D3D11_MAPPED_SUBRESOURCE mapped;
        if (FAILED(context->Map(_constants.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &mapped))) return false;

        auto constants = static_cast<CompositeConstants*>(mapped.pData);
        *constants = CompositeConstants{};
        constants->Opacity   = opacity;
        constants->Reproject = reprojection != nullptr ? 1u : 0u;

        if (reprojection != nullptr) {
            WriteBasis(reprojection->Current, constants->CurrentRight, constants->CurrentUp, constants->CurrentFront, constants->CurrentTan);
            WriteBasis(reprojection->Source,  constants->SourceRight,  constants->SourceUp,  constants->SourceFront,  constants->SourceTan);

            constants->ZFar       = reprojection->ZFar;
            constants->HasDepth   = reprojection->SceneDepth != nullptr ? 1u : 0u;
            constants->DepthUv[0] = reprojection->DepthUv[0];
            constants->DepthUv[1] = reprojection->DepthUv[1];


            for (int i = 0; i < 3; i++) {
                constants->SourceOffset[i] = reprojection->Current.Position[i] - reprojection->Source.Position[i];
            }
        }

        context->Unmap(_constants.Get(), 0);

        return true;
    }

    bool Compositor::EnsureWarpIndices(UINT columns, UINT rows) {
        if (_warpIndices != nullptr && _warpColumns == columns && _warpRows == rows) return true;

        std::vector<uint32_t> indices;
        indices.reserve(static_cast<size_t>(columns) * rows * 6);

        const UINT stride = columns + 1;
        for (UINT y = 0; y < rows; y++) {
            for (UINT x = 0; x < columns; x++) {
                const uint32_t topLeft = y * stride + x;
                const uint32_t bottom  = topLeft + stride;

                indices.insert(indices.end(), { topLeft, topLeft + 1, bottom, bottom, topLeft + 1, bottom + 1 });
            }
        }

        D3D11_BUFFER_DESC desc{};
        desc.ByteWidth = static_cast<UINT>(indices.size() * sizeof(uint32_t));
        desc.Usage     = D3D11_USAGE_IMMUTABLE;
        desc.BindFlags = D3D11_BIND_INDEX_BUFFER;

        D3D11_SUBRESOURCE_DATA data{ indices.data(), 0, 0 };

        _warpIndices.Reset();
        if (FAILED(_device->CreateBuffer(&desc, &data, &_warpIndices))) return false;

        _warpColumns    = columns;
        _warpRows       = rows;
        _warpIndexCount = static_cast<UINT>(indices.size());

        return true;
    }

    void Compositor::DrawWarped(ID3D11DeviceContext* context, ID3D11ShaderResourceView* layer, ID3D11ShaderResourceView* contentDepth, UINT width, UINT height, float opacity, const Reprojection& reprojection) {
        if (layer == nullptr || contentDepth == nullptr || _warpVertexShader == nullptr || width == 0 || height == 0) return;

        ComPtr<ID3D11Resource>  resource;
        ComPtr<ID3D11Texture2D> texture;
        contentDepth->GetResource(&resource);
        if (resource == nullptr || FAILED(resource.As(&texture))) return;

        D3D11_TEXTURE2D_DESC desc{};
        texture->GetDesc(&desc);

        if (!EnsureWarpIndices((desc.Width + WARP_CELL - 1) / WARP_CELL, (desc.Height + WARP_CELL - 1) / WARP_CELL)) return;

        StateBackup backup(context);

        if (!WriteConstants(context, opacity, &reprojection)) return;

        D3D11_VIEWPORT viewport{ 0.0f, 0.0f, static_cast<float>(width), static_cast<float>(height), 0.0f, 1.0f };
        context->RSSetViewports(1, &viewport);
        context->RSSetState(_rasterizerState.Get());

        const float blendFactor[4] = { 0, 0, 0, 0 };
        context->OMSetBlendState(_blendState.Get(), blendFactor, 0xFFFFFFFF);
        context->OMSetDepthStencilState(_depthStencilState.Get(), 0);

        context->IASetInputLayout(nullptr);
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->IASetIndexBuffer(_warpIndices.Get(), DXGI_FORMAT_R32_UINT, 0);

        ID3D11ShaderResourceView* resources[3] = { layer, nullptr, contentDepth };

        context->VSSetShader(_warpVertexShader.Get(), nullptr, 0);
        context->VSSetShaderResources(0, 3, resources);
        context->VSSetConstantBuffers(0, 1, _constants.GetAddressOf());
        context->GSSetShader(nullptr, nullptr, 0);
        context->HSSetShader(nullptr, nullptr, 0);
        context->DSSetShader(nullptr, nullptr, 0);
        context->PSSetShader(_warpPixelShader.Get(), nullptr, 0);
        context->PSSetShaderResources(0, 3, resources);

        ID3D11SamplerState* samplers[2] = { _pointSampler.Get(), _linearSampler.Get() };
        context->PSSetSamplers(0, 2, samplers);
        context->PSSetConstantBuffers(0, 1, _constants.GetAddressOf());

        context->DrawIndexed(_warpIndexCount, 0, 0);

        ID3D11ShaderResourceView* noResources[3] = { nullptr, nullptr, nullptr };
        context->VSSetShaderResources(0, 3, noResources);
        context->PSSetShaderResources(0, 3, noResources);
    }

}
