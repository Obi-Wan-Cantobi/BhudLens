using System.Collections.Generic;
using BhudLens.Install;
using Blish_HUD;
using Blish_HUD.Controls;
using Blish_HUD.Graphics.UI;
using Blish_HUD.Settings;
using Blish_HUD.Settings.UI.Views;
using Microsoft.Xna.Framework;

namespace BhudLens.UI {
    internal sealed class BhudLensSettingsView : View {

        private readonly BhudLensModule    _module;
        private readonly SettingCollection _settings;

        private readonly Dictionary<string, StatusIndicator> _indicators = new Dictionary<string, StatusIndicator>();

        private FlowPanel      _flowPanel;
        private FlowPanel      _indicatorPanel;
        private Label          _noticeLabel;
        private Label          _installLabel;
        private StandardButton _installButton;
        private ViewContainer  _settingsContainer;

        private string _lastMessage;

        public BhudLensSettingsView(BhudLensModule module, SettingCollection settings) {
            _module   = module;
            _settings = settings;
        }

        protected override void Build(Container buildPanel) {
            var flowPanel = _flowPanel = new FlowPanel() {
                FlowDirection       = ControlFlowDirection.SingleTopToBottom,
                ControlPadding      = new Vector2(0,  10),
                OuterControlPadding = new Vector2(10, 10),
                WidthSizingMode     = SizingMode.Fill,
                HeightSizingMode    = SizingMode.Fill,
                CanScroll           = true,
                Parent              = buildPanel
            };

            _indicatorPanel = new FlowPanel() {
                FlowDirection   = ControlFlowDirection.SingleLeftToRight,
                ControlPadding  = new Vector2(18, 0),
                WidthSizingMode = SizingMode.Fill,
                Height          = 20,
                Parent          = flowPanel
            };

            _noticeLabel = new Label() {
                Width          = buildPanel.Width - 40,
                AutoSizeHeight = true,
                WrapText       = true,
                TextColor      = new Color(255, 196, 92),
                Visible        = false,
                Parent         = flowPanel
            };

            var installRow = new FlowPanel() {
                FlowDirection    = ControlFlowDirection.SingleLeftToRight,
                ControlPadding   = new Vector2(10, 0),
                WidthSizingMode  = SizingMode.Fill,
                HeightSizingMode = SizingMode.AutoSize,
                Parent           = flowPanel
            };

            _installButton = new StandardButton() {
                Width  = 200,
                Parent = installRow
            };

            _installLabel = new Label() {
                Width          = buildPanel.Width - 260,
                AutoSizeHeight = true,
                WrapText       = true,
                Parent         = installRow
            };

            _settingsContainer = new ViewContainer() {
                WidthSizingMode  = SizingMode.Fill,
                HeightSizingMode = SizingMode.AutoSize,
                Parent           = flowPanel
            };

            _installButton.Click += delegate {
                _lastMessage = _module.RunInstallAction();
                RefreshStatus();
            };

            _module.StatusChanged   += OnStatusChanged;
            _module.SettingsChanged += ShowSettings;

            // Views are built off the main thread, but the module raises its events on it; refresh only from there.
            GameService.Overlay.QueueMainThreadUpdate(_ => {
                ShowSettings();
                RefreshStatus();
                _module.RefreshInstallState();
            });
        }

        // Settings are rebuilt when their availability changes, since Blish HUD only applies a disabled state on build.
        private void ShowSettings() {
            if (_settingsContainer == null) return;

            _settingsContainer.Show(new SettingsView(_settings));
        }

        private void OnStatusChanged() {
            RefreshStatus();
        }

        private void RefreshStatus() {
            if (_installButton == null) return;

            RefreshIndicators();

            // FlowPanel reflows when a child resizes, not when one is shown or hidden.
            string notice = _module.UnsupportedNotice;
            if (_noticeLabel.Visible != (notice != null) || _noticeLabel.Text != (notice ?? "")) {
                _noticeLabel.Text    = notice ?? "";
                _noticeLabel.Visible = notice != null;
                _flowPanel.RecalculateLayout();
            }

            var action = _module.GetInstallAction();

            _installButton.Text    = GetButtonText(action);
            _installButton.Enabled = action != InstallAction.Waiting && action != InstallAction.NoLoader && action != InstallAction.UpdateModule && action != InstallAction.UpToDate;
            _installLabel.Text     = string.IsNullOrEmpty(_lastMessage) ? _module.GetInstallText() : _lastMessage;

            _lastMessage = null;
        }

        private void RefreshIndicators() {
            if (_indicatorPanel == null) return;

            var seen = new HashSet<string>();

            foreach (var status in _module.GetFeatureStatuses()) {
                if (!_indicators.TryGetValue(status.Name, out var indicator)) {
                    indicator = new StatusIndicator(status.Name) { Parent = _indicatorPanel };
                    _indicators.Add(status.Name, indicator);
                }

                indicator.SetStatus(status.State, status.Details);
                seen.Add(status.Name);
            }

            foreach (var indicator in _indicators) {
                indicator.Value.Visible = seen.Contains(indicator.Key);
            }

            _indicatorPanel.RecalculateLayout();
        }

        private static string GetButtonText(InstallAction action) {
            switch (action) {
                case InstallAction.NoLoader:          return "Raidcore Nexus Not Found";
                case InstallAction.Install:           return "Install Addon";
                case InstallAction.Update:            return "Update Addon";
                case InstallAction.UpdateModule:      return "Module Update Required";
                case InstallAction.CloseGame:         return "Close Guild Wars 2";
                case InstallAction.UpToDate:          return "Addon Up to Date";
                default:                              return "Waiting for Guild Wars 2";
            }
        }

        protected override void Unload() {
            _module.StatusChanged   -= OnStatusChanged;
            _module.SettingsChanged -= ShowSettings;

            _indicators.Clear();

            _flowPanel         = null;
            _indicatorPanel    = null;
            _noticeLabel       = null;
            _installLabel      = null;
            _installButton     = null;
            _settingsContainer = null;
        }

    }
}
