using System;
using Blish_HUD;
using Microsoft.Xna.Framework;

namespace BhudLens.Capture {

    // Drawn by Game.Draw after Blish HUD has finished the frame, right before Present.
    internal sealed class FrameCaptureComponent : DrawableGameComponent {

        private readonly Action _onFrameDrawn;

        public FrameCaptureComponent(Game game, Action onFrameDrawn) : base(game) {
            _onFrameDrawn = onFrameDrawn;
            this.DrawOrder = int.MaxValue;
        }

        public override void Draw(GameTime gameTime) {
            using (GameService.Graphics.LendGraphicsDeviceContext()) {
                _onFrameDrawn();
            }
        }

    }
}
