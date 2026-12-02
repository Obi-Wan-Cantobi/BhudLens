using System;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.Mathematics.Interop;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace BhudLens.Interop {

    // MonoGame caches what it has bound, so anything changed behind its back must be put back exactly.
    internal sealed class D3DStateBackup : IDisposable {

        private readonly DeviceContext _context;

        private readonly RawViewportF[]     _viewports;
        private readonly RenderTargetView[] _renderTargets;
        private readonly DepthStencilView   _depthStencilView;
        private readonly RasterizerState    _rasterizer;
        private readonly BlendState         _blend;
        private readonly RawColor4          _blendFactor;
        private readonly int                _sampleMask;
        private readonly DepthStencilState  _depthStencil;
        private readonly int                _stencilRef;
        private readonly ShaderResourceView _psResource;
        private readonly SamplerState       _psSampler;
        private readonly Buffer             _psConstant;
        private readonly ShaderResourceView _vsResource;
        private readonly SamplerState       _vsSampler;
        private readonly Buffer             _vsConstant;
        private readonly PixelShader        _pixelShader;
        private readonly VertexShader       _vertexShader;
        private readonly GeometryShader     _geometryShader;
        private readonly PrimitiveTopology  _topology;
        private readonly InputLayout        _inputLayout;

        public D3DStateBackup(DeviceContext context) {
            _context = context;

            _viewports      = context.Rasterizer.GetViewports<RawViewportF>();
            _renderTargets  = context.OutputMerger.GetRenderTargets(OutputMergerStage.SimultaneousRenderTargetCount, out _depthStencilView);
            _rasterizer     = context.Rasterizer.State;
            _blend          = context.OutputMerger.GetBlendState(out _blendFactor, out _sampleMask);
            _depthStencil   = context.OutputMerger.GetDepthStencilState(out _stencilRef);
            _psResource     = context.PixelShader.GetShaderResources(0, 1)[0];
            _psSampler      = context.PixelShader.GetSamplers(0, 1)[0];
            _psConstant     = context.PixelShader.GetConstantBuffers(0, 1)[0];
            _vsResource     = context.VertexShader.GetShaderResources(0, 1)[0];
            _vsSampler      = context.VertexShader.GetSamplers(0, 1)[0];
            _vsConstant     = context.VertexShader.GetConstantBuffers(0, 1)[0];
            _pixelShader    = context.PixelShader.Get();
            _vertexShader   = context.VertexShader.Get();
            _geometryShader = context.GeometryShader.Get();
            _topology       = context.InputAssembler.PrimitiveTopology;
            _inputLayout    = context.InputAssembler.InputLayout;
        }

        public void Dispose() {
            _context.OutputMerger.SetRenderTargets(_depthStencilView, _renderTargets);
            _context.Rasterizer.SetViewports(_viewports, _viewports.Length);
            _context.Rasterizer.State = _rasterizer;
            _context.OutputMerger.SetBlendState(_blend, _blendFactor, _sampleMask);
            _context.OutputMerger.SetDepthStencilState(_depthStencil, _stencilRef);
            _context.PixelShader.SetShaderResource(0, _psResource);
            _context.PixelShader.SetSampler(0, _psSampler);
            _context.PixelShader.SetConstantBuffer(0, _psConstant);
            _context.VertexShader.SetShaderResource(0, _vsResource);
            _context.VertexShader.SetSampler(0, _vsSampler);
            _context.VertexShader.SetConstantBuffer(0, _vsConstant);
            _context.PixelShader.Set(_pixelShader);
            _context.VertexShader.Set(_vertexShader);
            _context.GeometryShader.Set(_geometryShader);
            _context.InputAssembler.PrimitiveTopology = _topology;
            _context.InputAssembler.InputLayout       = _inputLayout;

            foreach (var target in _renderTargets) {
                target?.Dispose();
            }

            _depthStencilView?.Dispose();
            _rasterizer?.Dispose();
            _blend?.Dispose();
            _depthStencil?.Dispose();
            _psResource?.Dispose();
            _psSampler?.Dispose();
            _psConstant?.Dispose();
            _vsResource?.Dispose();
            _vsSampler?.Dispose();
            _vsConstant?.Dispose();
            _pixelShader?.Dispose();
            _vertexShader?.Dispose();
            _geometryShader?.Dispose();
            _inputLayout?.Dispose();
        }

    }
}
