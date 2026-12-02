using System;
using System.Reflection;
using Blish_HUD;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using D3D11 = SharpDX.Direct3D11;
using DXGI = SharpDX.DXGI;

namespace BhudLens.Interop {

    // Blish HUD and MonoGame (3.8.0.1641 WindowsDX) internals that modules can't reach otherwise.
    internal static class BlishInternals {

        private const BindingFlags INSTANCE_FLAGS = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags STATIC_FLAGS   = BindingFlags.Static   | BindingFlags.NonPublic;

        private static readonly FieldInfo _blishInstanceField = typeof(GameService).Assembly.GetType("Blish_HUD.BlishHud")?.GetField("Instance", STATIC_FLAGS);

        private static readonly FieldInfo _d3dDeviceField        = typeof(GraphicsDevice).GetField("_d3dDevice",        INSTANCE_FLAGS);
        private static readonly FieldInfo _d3dContextField       = typeof(GraphicsDevice).GetField("_d3dContext",       INSTANCE_FLAGS);
        private static readonly FieldInfo _renderTargetViewField = typeof(GraphicsDevice).GetField("_renderTargetView", INSTANCE_FLAGS);
        private static readonly FieldInfo _textureField          = typeof(Texture).GetField("_texture",                 INSTANCE_FLAGS);
        private static readonly FieldInfo _depthViewField        = typeof(RenderTarget2D).GetField("_depthStencilView", INSTANCE_FLAGS);

        public static bool IsSupported => _blishInstanceField    != null
                                       && _d3dDeviceField        != null
                                       && _d3dContextField       != null
                                       && _renderTargetViewField != null
                                       && _textureField          != null;

        public static Game BlishGame => _blishInstanceField?.GetValue(null) as Game;

        public static IntPtr FormHandle => BlishGame?.Window?.Handle ?? IntPtr.Zero;

        public static GraphicsDevice GraphicsDevice => GameService.Graphics.GraphicsDeviceManager.GraphicsDevice;

        public static D3D11.Device GetDevice(GraphicsDevice graphicsDevice) {
            return _d3dDeviceField.GetValue(graphicsDevice) as D3D11.Device;
        }

        public static D3D11.DeviceContext GetContext(GraphicsDevice graphicsDevice) {
            return _d3dContextField.GetValue(graphicsDevice) as D3D11.DeviceContext;
        }

        public static D3D11.RenderTargetView GetBackBufferView(GraphicsDevice graphicsDevice) {
            return _renderTargetViewField.GetValue(graphicsDevice) as D3D11.RenderTargetView;
        }

        public static D3D11.Texture2D GetTexture(Texture texture) {
            return _textureField.GetValue(texture) as D3D11.Texture2D;
        }

        public static D3D11.DepthStencilView GetDepthView(RenderTarget2D target) {
            return _depthViewField?.GetValue(target) as D3D11.DepthStencilView;
        }

        public static long GetAdapterLuid(D3D11.Device device) {
            using (var dxgiDevice = device.QueryInterface<DXGI.Device>())
            using (var adapter = dxgiDevice.Adapter) {
                return adapter.Description.Luid;
            }
        }

    }
}
