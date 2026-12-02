using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Blish_HUD;
using Blish_HUD.Entities;
using BhudLens.Interop;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BhudLens.Capture {

    // World.Render sorts by DrawOrder descending: +Infinity draws first and NaN draws last,
    // so these two entities bracket every other entity and redirect them into their own target.
    // Element depth for camera correction is written during the visible pass, which lets the transparent parts of one
    // element clip those drawn after it. SeparateDepthPass avoids that with a second, depth-only pass, at twice the cost.
    internal sealed class WorldLayerBracket : IDisposable {

        private sealed class BracketEntity : IEntity {

            private readonly Action<GraphicsDevice, ICamera> _render;

            public float DrawOrder { get; }

            public BracketEntity(float drawOrder, Action<GraphicsDevice, ICamera> render) {
                this.DrawOrder = drawOrder;
                _render        = render;
            }

            public void Update(GameTime gameTime) { /* NOOP */ }

            public void Render(GraphicsDevice graphicsDevice, IWorld world, ICamera camera) {
                _render(graphicsDevice, camera);
            }

        }

        private readonly BracketEntity  _begin;
        private readonly BracketEntity  _end;

        private const string OVERLAY_TEXT_KEY = "BhudLens.WorldPasses";
        private const string NOT_DRAWN        = "BhudLens World Pass: not drawn";

        private readonly Stopwatch _passTimer = new Stopwatch();

        private IEntity[] _entities   = Array.Empty<IEntity>();
        private ulong[]   _drawOrder  = Array.Empty<ulong>();
        private int       _depthCount;

        private long   _worldTicks;
        private long   _depthTicks;
        private int    _timedFrames;
        private long   _timedSince = Stopwatch.GetTimestamp();
        private string _timing     = NOT_DRAWN;

        private RenderTarget2D _target;
        private bool           _active;
        private bool           _separateDepth;
        private MumbleCamera   _camera;

        public FramePublisher Publisher { get; set; }

        public DepthSeeder Seeder { get; set; }

        public bool Occlusion { get; set; }

        public bool VisualizeOcclusion { get; set; }

        public float OcclusionTolerance { get; set; }

        public ContentDepthCapture DepthCapture { get; set; }

        public DepthWriteOverride DepthWrites { get; set; }

        public bool SeparateDepthPass { get; set; }

        public bool Enabled { get; set; }

        public bool RenderedThisFrame { get; private set; }

        public WorldLayerBracket() {
            _begin     = new BracketEntity(float.PositiveInfinity, Begin);
            _end       = new BracketEntity(float.NaN,              End);

            GameService.Graphics.World.AddEntities(new IEntity[] { _begin, _end });
            GameService.Debug.OverlayTexts.TryAdd(OVERLAY_TEXT_KEY, _ => Stopwatch.GetTimestamp() - _timedSince > 2 * Stopwatch.Frequency ? NOT_DRAWN : _timing);
        }

        public void ResetFrame() {
            this.RenderedThisFrame = false;
        }

        private void Begin(GraphicsDevice graphicsDevice, ICamera camera) {
            if (!this.Enabled || this.Publisher == null) return;

            var parameters = graphicsDevice.PresentationParameters;

            if (_target == null
             || _target.Width                 != parameters.BackBufferWidth
             || _target.Height                != parameters.BackBufferHeight
             || _target.MultiSampleCount      != parameters.MultiSampleCount) {
                _target?.Dispose();
                _target = new RenderTarget2D(graphicsDevice,
                                             parameters.BackBufferWidth,
                                             parameters.BackBufferHeight,
                                             false,
                                             SurfaceFormat.Color,
                                             DepthFormat.Depth24Stencil8,
                                             parameters.MultiSampleCount,
                                             RenderTargetUsage.DiscardContents);
            }

            graphicsDevice.SetRenderTarget(_target);
            graphicsDevice.Clear(Color.Transparent);

            _camera = MumbleCamera.FromBlish();

            if (this.Occlusion) {
                var playerCamera = GameService.Gw2Mumble.PlayerCamera;
                this.Seeder?.Seed(graphicsDevice, _camera, playerCamera.NearPlaneRenderDistance, playerCamera.FarPlaneRenderDistance, this.OcclusionTolerance, this.VisualizeOcclusion);
            }

            _separateDepth = this.SeparateDepthPass;

            if (!_separateDepth && this.DepthCapture != null) {
                this.DepthWrites?.Enable(graphicsDevice);
            }

            _active = true;

            _passTimer.Restart();
        }

        private void End(GraphicsDevice graphicsDevice, ICamera camera) {
            if (!_active) return;

            _active = false;

            _worldTicks += _passTimer.ElapsedTicks;

            this.DepthWrites?.Disable(graphicsDevice);

            var capture = this.DepthCapture;
            if (capture != null && _separateDepth) {
                _passTimer.Restart();
                RenderDepth(graphicsDevice, camera);
                _depthTicks += _passTimer.ElapsedTicks;
            }

            UpdateTiming();

            graphicsDevice.SetRenderTarget(null);
            graphicsDevice.Clear(Color.Transparent);

            var playerCamera = GameService.Gw2Mumble.PlayerCamera;

            this.Publisher?.PublishWorld(graphicsDevice, _target, _camera, capture == null ? null : (Func<SharpDX.Direct3D11.Texture2D, bool>)(output => capture.Capture(graphicsDevice, _target, output, playerCamera.NearPlaneRenderDistance, playerCamera.FarPlaneRenderDistance)));

            this.RenderedThisFrame = true;
        }

        private void RenderDepth(GraphicsDevice graphicsDevice, ICamera camera) {
            var depthWrites = this.DepthWrites;
            var depthView   = BlishInternals.GetDepthView(_target);
            if (depthWrites == null || depthView == null) return;

            var world = GameService.Graphics.World;
            int count = SortEntities(world);

            // MonoGame only binds targets in SetRenderTarget, so the depth stays bound alone until End rebinds the backbuffer.
            BlishInternals.GetContext(graphicsDevice).OutputMerger.SetRenderTargets(depthView, Array.Empty<SharpDX.Direct3D11.RenderTargetView>());

            graphicsDevice.BlendState        = BlendState.AlphaBlend;
            graphicsDevice.DepthStencilState = DepthStencilState.DepthRead;
            graphicsDevice.SamplerStates[0]  = SamplerState.LinearWrap;
            graphicsDevice.RasterizerState   = RasterizerState.CullNone;

            depthWrites.Enable(graphicsDevice);

            try {
                for (int i = 0; i < count; i++) {
                    _entities[StableSortKey.GetIndex(_drawOrder[i])].Render(graphicsDevice, world, camera);
                }
            } finally {
                depthWrites.Disable(graphicsDevice);
                Array.Clear(_entities, 0, count);
            }
        }

        // Same order as World.Render, reusing buffers so the depth pass doesn't allocate beyond World.Entities' copy.
        private int SortEntities(World world) {
            int count = 0;

            foreach (var entity in world.Entities) {
                if (entity == _begin || entity == _end) continue;

                if (count == _entities.Length) {
                    Array.Resize(ref _entities, count + count / 4 + 16);
                    Array.Resize(ref _drawOrder, _entities.Length);
                }

                _entities[count]  = entity;
                _drawOrder[count] = StableSortKey.Descending(entity.DrawOrder, count);
                count++;
            }

            Array.Sort(_drawOrder, 0, count);

            _depthCount = count;
            return count;
        }

        private void UpdateTiming() {
            _timedFrames++;

            long now = Stopwatch.GetTimestamp();
            if (now - _timedSince < Stopwatch.Frequency) return;

            double toMs = 1000.0 / Stopwatch.Frequency / _timedFrames;

            _timing = _separateDepth
                ? $"BhudLens World Pass: {_worldTicks * toMs:0.00} ms, Depth Pass: {_depthTicks * toMs:0.00} ms ({_depthCount} entities)"
                : $"BhudLens World Pass: {_worldTicks * toMs:0.00} ms, Depth Pass: off";

            _worldTicks  = 0;
            _depthTicks  = 0;
            _timedFrames = 0;
            _timedSince  = now;
        }

        private static class StableSortKey {

            [StructLayout(LayoutKind.Explicit)]
            private struct FloatBits {
                [FieldOffset(0)] public float F;
                [FieldOffset(0)] public uint  U;
            }

            private static uint OrderedBits(float key) {
                if (float.IsNaN(key)) return 0;
                if (key == 0f) key = 0f;

                uint bits = new FloatBits { F = key }.U;
                return (bits & 0x80000000u) != 0 ? ~bits : bits | 0x80000000u;
            }

            public static ulong Descending(float key, int index) => ((ulong)~OrderedBits(key) << 32) | (uint)index;

            public static int GetIndex(ulong sortKey) => (int)(uint)sortKey;

        }

        public void Dispose() {
            this.Enabled = false;

            GameService.Graphics.World.RemoveEntities(new IEntity[] { _begin, _end });
            GameService.Debug.OverlayTexts.Remove(OVERLAY_TEXT_KEY);

            _target?.Dispose();
            _target = null;
        }

    }
}
