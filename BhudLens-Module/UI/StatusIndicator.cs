using Blish_HUD;
using Blish_HUD.Controls;
using Microsoft.Xna.Framework;

namespace BhudLens.UI {

    internal enum IndicatorState {
        Inactive,
        Active,
        Warning
    }

    // Styled after Blish HUD's ConnectionStatusView: a tinted status icon and a name, with the details in a tooltip.
    internal sealed class StatusIndicator : Panel {

        private static readonly Color WarningColor = new Color(255, 196, 92);

        private readonly Image _statusImage;
        private readonly Label _nameLabel;

        public StatusIndicator(string name) {
            this.Height = 20;

            _statusImage = new Image() {
                Size     = new Point(16, 16),
                Location = new Point(2,  2),
                Texture  = GameService.Content.GetTexture(@"157330-cantint"),
                Parent   = this
            };

            _nameLabel = new Label() {
                Text          = name,
                Height        = this.Height,
                AutoSizeWidth = true,
                Location      = new Point(20, 0),
                ShowShadow    = true,
                Parent        = this
            };

            this.Width = _nameLabel.Right;
        }

        public void SetStatus(IndicatorState state, string details) {
            _statusImage.Tint = state == IndicatorState.Active  ? Color.LightGreen
                              : state == IndicatorState.Warning ? WarningColor
                                                                : Color.White;

            _statusImage.BasicTooltipText = details;
            _nameLabel.BasicTooltipText   = details;
        }

    }
}
