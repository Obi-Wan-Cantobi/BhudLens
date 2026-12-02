#include "StateBackup.h"

namespace bhudlens {

    template <typename T>
    static void SafeRelease(T*& resource) {
        if (resource != nullptr) {
            resource->Release();
            resource = nullptr;
        }
    }

    StateBackup::StateBackup(ID3D11DeviceContext* context) : _context(context) {
        _context->RSGetScissorRects(&_scissorCount, _scissors);
        _context->RSGetViewports(&_viewportCount, _viewports);
        _context->RSGetState(&_rasterizer);
        _context->OMGetBlendState(&_blend, _blendFactor, &_sampleMask);
        _context->OMGetDepthStencilState(&_depthStencil, &_stencilRef);
        _context->OMGetRenderTargets(D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT, _renderTargets, &_depthStencilView);
        _context->PSGetShaderResources(0, 3, _psResources);
        _context->PSGetSamplers(0, 2, _psSamplers);
        _context->PSGetConstantBuffers(0, 1, &_psConstant);
        _context->VSGetShaderResources(0, 3, _vsResources);
        _context->VSGetConstantBuffers(0, 1, &_vsConstant);
        _context->PSGetShader(&_ps, _psInstances, &_psInstanceCount);
        _context->VSGetShader(&_vs, _vsInstances, &_vsInstanceCount);
        _context->GSGetShader(&_gs, _gsInstances, &_gsInstanceCount);
        _context->HSGetShader(&_hs, nullptr, nullptr);
        _context->DSGetShader(&_ds, nullptr, nullptr);
        _context->IAGetPrimitiveTopology(&_topology);
        _context->IAGetIndexBuffer(&_indexBuffer, &_indexFormat, &_indexOffset);
        _context->IAGetVertexBuffers(0, 1, &_vertexBuffer, &_vertexStride, &_vertexOffset);
        _context->IAGetInputLayout(&_inputLayout);
    }

    StateBackup::~StateBackup() {
        _context->RSSetScissorRects(_scissorCount, _scissors);
        _context->RSSetViewports(_viewportCount, _viewports);
        _context->RSSetState(_rasterizer);
        _context->OMSetBlendState(_blend, _blendFactor, _sampleMask);
        _context->OMSetDepthStencilState(_depthStencil, _stencilRef);
        _context->OMSetRenderTargets(D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT, _renderTargets, _depthStencilView);
        _context->PSSetShaderResources(0, 3, _psResources);
        _context->PSSetSamplers(0, 2, _psSamplers);
        _context->PSSetConstantBuffers(0, 1, &_psConstant);
        _context->VSSetShaderResources(0, 3, _vsResources);
        _context->VSSetConstantBuffers(0, 1, &_vsConstant);
        _context->PSSetShader(_ps, _psInstances, _psInstanceCount);
        _context->VSSetShader(_vs, _vsInstances, _vsInstanceCount);
        _context->GSSetShader(_gs, _gsInstances, _gsInstanceCount);
        _context->HSSetShader(_hs, nullptr, 0);
        _context->DSSetShader(_ds, nullptr, 0);
        _context->IASetPrimitiveTopology(_topology);
        _context->IASetIndexBuffer(_indexBuffer, _indexFormat, _indexOffset);
        _context->IASetVertexBuffers(0, 1, &_vertexBuffer, &_vertexStride, &_vertexOffset);
        _context->IASetInputLayout(_inputLayout);

        SafeRelease(_rasterizer);
        SafeRelease(_blend);
        SafeRelease(_depthStencil);
        for (auto& target : _renderTargets) SafeRelease(target);
        SafeRelease(_depthStencilView);
        for (auto& resource : _psResources) SafeRelease(resource);
        for (auto& sampler : _psSamplers) SafeRelease(sampler);
        SafeRelease(_psConstant);
        for (auto& resource : _vsResources) SafeRelease(resource);
        SafeRelease(_vsConstant);
        SafeRelease(_ps);
        SafeRelease(_vs);
        SafeRelease(_gs);
        SafeRelease(_hs);
        SafeRelease(_ds);
        for (UINT i = 0; i < _psInstanceCount; i++) SafeRelease(_psInstances[i]);
        for (UINT i = 0; i < _vsInstanceCount; i++) SafeRelease(_vsInstances[i]);
        for (UINT i = 0; i < _gsInstanceCount; i++) SafeRelease(_gsInstances[i]);
        SafeRelease(_indexBuffer);
        SafeRelease(_vertexBuffer);
        SafeRelease(_inputLayout);
    }

}
