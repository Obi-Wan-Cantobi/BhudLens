using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Threading.Tasks;
using Blish_HUD;
using Blish_HUD.Graphics.UI;
using Blish_HUD.Modules;
using Blish_HUD.Settings;
using BhudLens.Capture;
using BhudLens.Install;
using BhudLens.Interop;
using BhudLens.Ipc;
using BhudLens.Overlay;
using BhudLens.Settings;
using BhudLens.UI;
using Microsoft.Xna.Framework;


namespace BhudLens {

    [Export(typeof(Module))]
    public class BhudLensModule : Module {

        private static readonly Logger Logger = Logger.GetLogger<BhudLensModule>();

        private const int MISMATCH_PROBE_MS = 2000;

        // good_render::MomentId
        private const uint MOMENT_WORLD_FINISHED = 3;
        private const uint MOMENT_BEFORE_WINDOWS = 4;

        internal event Action StatusChanged;
        internal event Action SettingsChanged;

        #region Settings

        private SettingEntry<bool>                _enabledSetting;
        private SettingEntry<WorldLayerPlacement> _placementSetting;
        private SettingEntry<bool>                _occlusionSetting;
        private SettingEntry<float>               _toleranceSetting;
        private SettingEntry<bool>                _realTimeSetting;
        private SettingEntry<bool>                _depthPassSetting;
        private SettingEntry<bool>                _debugOverlaySetting;

        #endregion

        private readonly OverlayVisibility _visibility = new OverlayVisibility();

        private RealTimeSource        _realTimeSource;
        private MumbleOverride        _mumbleOverride;
        private AddonInstaller        _installer;
        private SharedBlock           _block;
        private FramePublisher        _publisher;
        private DepthSeeder           _seeder;
        private ContentDepthCapture   _depthCapture;
        private DepthWriteOverride    _depthWrites;
        private WorldLayerBracket     _bracket;
        private FrameCaptureComponent _component;

        private long _luid;
        private uint _mismatchedVersion;
        private int  _lastMismatchProbe;

        private bool _goodRenderAvailable;
        private bool _realTimeAvailable;
        private bool _unsupportedGpu;

        private StatusInputs? _lastStatus;
        private int    _lastSettingsState = -1;

        [ImportingConstructor]
        public BhudLensModule([Import("ModuleParameters")] ModuleParameters moduleParameters) : base(moduleParameters) { /* NOOP */ }

        protected override void DefineSettings(SettingCollection settings) {
            _enabledSetting = settings.DefineSetting("Enabled", true,
                                                     () => "Render In-Game",
                                                     () => "Draw Blish HUD inside Guild Wars 2 through the BhudLens addon instead of in its overlay window.");

            _occlusionSetting = settings.DefineSetting("Occlusion", true,
                                                       () => "Hide Behind Terrain",
                                                       () => "Hide 3D elements, like markers and trails, behind the game's terrain, buildings and characters."
                                                           + Unavailable(this.IsWorldLayerSplit, "requires the gw2-good-render Nexus addon, with 3D elements drawn under the game's UI."));

            _realTimeSetting = settings.DefineSetting("RealTime", true,
                                                      () => "Use RTAPI Positions",
                                                      () => "Give Blish HUD and its modules the game's real-time camera and character position instead of MumbleLink's, which trails slightly behind."
                                                          + Unavailable(_realTimeAvailable, "requires the RTAPI Nexus addon."));

            _depthPassSetting = settings.DefineSetting("SeparateDepthPass", true,
                                                       () => "Prevent Overlap Clipping",
                                                       () => "Stop overlapping 3D elements, like trails crossing each other, from cutting see-through rectangles out of one another. This will have an impact on FPS proportional to the number of 3D elements in the world."
                                                           + Unavailable(this.IsWorldLayerSplit, "requires the gw2-good-render Nexus addon, with 3D elements drawn under the game's UI."));

            _placementSetting = settings.DefineSetting("WorldLayer", WorldLayerPlacement.UnderGameHud,
                                                       () => "Draw 3D Elements",
                                                       () => "Where 3D elements from Blish HUD modules, like markers and trails, are drawn relative to the game's own interface."
                                                           + Unavailable(_goodRenderAvailable, "requires the gw2-good-render Nexus addon. Until then, they're drawn over the game's UI."));

            _toleranceSetting = settings.DefineSetting("OcclusionTolerance", 0.2f,
                                                       () => "Occlusion Tolerance",
                                                       () => "How far 3D elements can sit below a surface before it hides them. Raise it if trails disappear into hills; lower it if things show through walls."
                                                           + Unavailable(this.IsOcclusionAvailable, "requires Hide Behind Terrain."));
            _toleranceSetting.SetRange(0f, 3f);

            _debugOverlaySetting = settings.DefineSetting("DebugOverlay", false,
                                                          () => "Debug Overlay",
                                                          () => "Tint the surfaces 3D elements hide behind, in 5 m bands from blue (near) to orange (far).");
        }

        private static string Unavailable(bool available, string reason) {
            return available ? "" : "\n\nUnavailable: " + reason;
        }

        public override IView GetSettingsView() {
            return new BhudLensSettingsView(this, this.ModuleParameters.SettingsManager.ModuleSettings);
        }

        protected override void Initialize() {
            _installer      = new AddonInstaller(this.ModuleParameters.ContentsManager);
            _realTimeSource = new RealTimeSource(() => _block);
            _mumbleOverride = new MumbleOverride(_realTimeSource);
        }

        protected override Task LoadAsync() {
            if (!BlishInternals.IsSupported) {
                Logger.Warn("This version of Blish HUD exposes an unexpected graphics layout. BhudLens will stay inactive.");
            } else {
                DepthSeeder.Precompile();
                ContentDepthCapture.Precompile();
            }

            return Task.CompletedTask;
        }

        protected override void OnModuleLoaded(EventArgs e) {
            if (BlishInternals.IsSupported) {
                _bracket = new WorldLayerBracket();

                if (DepthWriteOverride.IsSupported) {
                    _depthCapture         = new ContentDepthCapture();
                    _depthWrites          = new DepthWriteOverride();
                    _bracket.DepthCapture = _depthCapture;
                    _bracket.DepthWrites  = _depthWrites;
                }

                GameService.Graphics.GraphicsDeviceManager.DeviceReset += GraphicsDeviceManagerOnDeviceReset;
                GameService.Overlay.QueueMainThreadUpdate(_ => AttachComponent());
            }

            UpdateSettingsState();

            base.OnModuleLoaded(e);
        }

        private void AttachComponent() {
            var game = BlishInternals.BlishGame;
            if (game == null) {
                Logger.Warn("Unable to find the Blish HUD game instance.");
                return;
            }

            _luid      = BlishInternals.GetAdapterLuid(BlishInternals.GetDevice(BlishInternals.GraphicsDevice));
            _component = new FrameCaptureComponent(game, OnFrameDrawn);

            game.Components.Add(_component);
        }

        private void GraphicsDeviceManagerOnDeviceReset(object sender, EventArgs e) {
            _publisher?.Reset();
            _seeder?.Reset();
            _depthCapture?.Reset();
            _depthWrites?.Dispose();
            _luid = BlishInternals.GetAdapterLuid(BlishInternals.GetDevice(BlishInternals.GraphicsDevice));
        }

        #region Update

        protected override void Update(GameTime gameTime) {
            if (_bracket == null) return;

            EnsureBlock();

            bool connected  = _block != null && _block.IsAddonAlive;
            var  addonFlags = connected ? _block.AddonFlags : AddonFlags.None;

            // gw2-good-render serves no moments while the full map is open, so it stays available until the addon goes away.
            _goodRenderAvailable = connected && (_goodRenderAvailable || (addonFlags & AddonFlags.GoodRender) != 0);
            _realTimeAvailable   = connected && _block.TryReadRealTime(out _);

            _unsupportedGpu = connected
                           && ((_block.AddonLuid != 0 && _luid != 0 && _block.AddonLuid != _luid)
                            || (addonFlags & AddonFlags.GpuFailed) != 0);

            _mumbleOverride.Update(_realTimeSetting.Value && _realTimeAvailable);

            if (_block != null) {
                ProbeMismatchedAddon(connected);

                bool active    = _enabledSetting.Value && !_unsupportedGpu;
                bool hide      = active && connected && (addonFlags & AddonFlags.Compositing) != 0;
                bool split     = hide && this.IsWorldLayerSplit;
                bool occlusion = split && _occlusionSetting.Value;

                _bracket.Enabled            = split;
                _bracket.Occlusion          = occlusion && (addonFlags & AddonFlags.Depth) != 0;
                _bracket.Publisher          = _publisher;
                _bracket.Seeder             = _seeder;
                _bracket.OcclusionTolerance = _toleranceSetting.Value;
                _bracket.VisualizeOcclusion = _debugOverlaySetting.Value;
                _bracket.SeparateDepthPass  = _depthPassSetting.Value;

                var flags = ModuleFlags.None;
                if (active)    flags |= ModuleFlags.Active;
                if (split)     flags |= ModuleFlags.WorldSplit;
                if (occlusion) flags |= ModuleFlags.Occlusion;

                _block.Heartbeat(flags, _luid, _placementSetting.Value == WorldLayerPlacement.UnderGameHud ? MOMENT_WORLD_FINISHED : MOMENT_BEFORE_WINDOWS);
                _visibility.Update(hide);
            } else {
                _bracket.Enabled = false;
                _visibility.Update(false);
            }

            UpdateSettingsState();
            UpdateStatus();
        }

        private bool IsWorldLayerSplit    => _goodRenderAvailable && _placementSetting.Value != WorldLayerPlacement.OverGameUi;
        private bool IsOcclusionAvailable => this.IsWorldLayerSplit && _occlusionSetting.Value;

        // Blish HUD applies a disabled setting when its view is built, so the settings are rebuilt when availability changes.
        private void UpdateSettingsState() {
            int state = (_goodRenderAvailable       ? 1 : 0)
                      | (this.IsWorldLayerSplit    ? 2 : 0)
                      | (this.IsOcclusionAvailable ? 4 : 0)
                      | (_realTimeAvailable        ? 8 : 0);
            if (state == _lastSettingsState) return;

            _lastSettingsState = state;

            _placementSetting.SetDisabled(!_goodRenderAvailable);
            _occlusionSetting.SetDisabled(!this.IsWorldLayerSplit);
            _depthPassSetting.SetDisabled(!this.IsWorldLayerSplit);
            _toleranceSetting.SetDisabled(!this.IsOcclusionAvailable);
            _realTimeSetting.SetDisabled(!_realTimeAvailable);
            _debugOverlaySetting.SetDisabled(!this.IsOcclusionAvailable);

            this.SettingsChanged?.Invoke();
        }

        private void ProbeMismatchedAddon(bool connected) {
            if (connected) {
                _mismatchedVersion = 0;
                return;
            }

            if (unchecked(Environment.TickCount - _lastMismatchProbe) < MISMATCH_PROBE_MS) return;

            _lastMismatchProbe = Environment.TickCount;
            _mismatchedVersion = SharedBlock.FindMismatchedAddon(_block.ProcessId);
        }

        private void EnsureBlock() {
            var gw2 = GameService.GameIntegration.Gw2Instance;

            int processId = gw2.Gw2IsRunning ? gw2.Gw2Process?.Id ?? 0 : 0;

            if (_block != null && _block.ProcessId == processId) return;

            CloseBlock();

            if (processId == 0) return;

            _block = SharedBlock.Open(processId);
            if (_block != null) {
                _publisher = new FramePublisher(_block);
                _seeder    = new DepthSeeder(_block);
            }

            RefreshInstallState();
        }

        private void CloseBlock() {
            if (_bracket != null) {
                _bracket.Enabled   = false;
                _bracket.Occlusion = false;
                _bracket.Publisher = null;
                _bracket.Seeder    = null;
            }

            _publisher?.Dispose();
            _seeder?.Dispose();
            _block?.Dispose();

            _publisher = null;
            _seeder    = null;
            _block     = null;
        }

        private void OnFrameDrawn() {
            _depthWrites?.Disable(BlishInternals.GraphicsDevice);

            if (_block == null || _publisher == null) return;

            bool worldRendered = _bracket.RenderedThisFrame;
            _bracket.ResetFrame();

            if (!_enabledSetting.Value || _unsupportedGpu || !_block.IsAddonAlive) return;

            if (!worldRendered) {
                _publisher.InvalidateWorld();
            }

            _publisher.PublishUi(BlishInternals.GraphicsDevice);
        }

        #endregion

        #region Install

        internal void RefreshInstallState() {
            _installer?.RefreshInBackground(() => this.StatusChanged?.Invoke());
        }

        internal InstallAction GetInstallAction() {
            if (_installer == null) return InstallAction.Waiting;

            // Nexus keeps the addon updated from its releases, so a newer protocol means this module is behind. Installing
            // the bundled addon over it would be a downgrade that Nexus undoes on its next update check.
            if (_mismatchedVersion > IpcConstants.IPC_VERSION) return InstallAction.UpdateModule;

            switch (_installer.State) {
                case InstallState.NoLoader:          return InstallAction.NoLoader;
                case InstallState.NotInstalled:      return InstallAction.Install;
                case InstallState.Outdated:          return InstallAction.Update;
                case InstallState.IncompatibleNewer: return InstallAction.UpdateModule;
                case InstallState.UpToDate:
                    return this.IsRestartRequired ? InstallAction.CloseGame : InstallAction.UpToDate;
                default: return InstallAction.Waiting;
            }
        }

        // The game has to restart when the installed addon isn't what it's running: not loaded at all, built for another
        // protocol, or a different build than the one on disk.
        private bool IsRestartRequired {
            get {
                if (_block == null)          return false;
                if (_mismatchedVersion != 0) return true;
                if (!_block.IsAddonAlive)    return true;

                uint installed = _installer.Installed?.BuildStamp ?? 0;
                return installed != 0 && _block.AddonBuild != installed;
            }
        }

        internal string RunInstallAction() {
            string message;

            switch (GetInstallAction()) {
                case InstallAction.Install:
                case InstallAction.Update:
                    _installer.Install(out message);
                    break;
                case InstallAction.CloseGame:
                    message = CloseGame();
                    break;
                default:
                    message = "";
                    break;
            }

            this.StatusChanged?.Invoke();
            return message;
        }

        private static string CloseGame() {
            var process = GameService.GameIntegration.Gw2Instance.Gw2Process;

            try {
                if (process != null && !process.HasExited && process.CloseMainWindow()) {
                    return "Guild Wars 2 is closing. Launch it again to load the addon.";
                }
            } catch (Exception ex) {
                Logger.Warn(ex, "Failed to close Guild Wars 2.");
            }

            return "Guild Wars 2 could not be closed. Close it manually, then launch it again.";
        }

        internal string GetInstallText() {
            if (_installer == null) return "";

            string loader    = _installer.Loader == AddonLoader.Nexus ? "Raidcore Nexus" : "ArcDps";
            string target    = _installer.GetRelativePath(_installer.TargetPath);
            string installed = _installer.Installed?.FileVersion.ToString(3);
            string bundled   = _installer.BundledVersion?.ToString(3);

            switch (GetInstallAction()) {
                case InstallAction.NoLoader:
                    return "Install Raidcore Nexus (recommended) or ArcDps to use BhudLens.";
                case InstallAction.Install:
                    return $"Installs to {target} for {loader}.";
                case InstallAction.Update:
                    return installed == bundled
                        ? "The installed addon is from an older build of BhudLens."
                        : $"Update available: {installed} to {bundled}.";
                case InstallAction.UpdateModule:
                    return $"The installed addon{(installed == null ? "" : $" ({installed})")} is newer than this module supports. Update BhudLens in Blish HUD's module settings, then restart Blish HUD.";
                case InstallAction.CloseGame:
                    return "Restart Guild Wars 2 to load the installed addon.";
                case InstallAction.UpToDate:
                    return $"Installed for {loader}: {target}";
                default:
                    return "";
            }
        }

        #endregion

        #region Status

        internal string UnsupportedNotice => _unsupportedGpu
            ? "In-game rendering isn't supported while Blish HUD and Guild Wars 2 run on different graphics cards. In Windows, open Settings > System > Display > Graphics and set both to the same GPU, then restart them."
            : null;

        internal IReadOnlyList<FeatureStatus> GetFeatureStatuses() {
            bool connected = _block != null && _block.IsAddonAlive;

            return new List<FeatureStatus>(4) {
                GetAddonStatus(connected),
                GetRenderingStatus(connected),

                _goodRenderAvailable ? new FeatureStatus("gw2-good-render", IndicatorState.Active,   "Connected. Markers and trails can be drawn under the game's UI and hidden behind terrain.")
                                     : new FeatureStatus("gw2-good-render", IndicatorState.Inactive, "Not detected. Install the gw2-good-render Nexus addon to draw markers and trails under the game's UI and hide them behind terrain."),

                _realTimeAvailable ? new FeatureStatus("RTAPI", IndicatorState.Active,   _realTimeSetting.Value ? "Connected. Blish HUD and its modules use the game's real-time camera and character position." : "Connected, but Use RTAPI Positions is disabled.")
                                   : new FeatureStatus("RTAPI", IndicatorState.Inactive, _block?.AddonHost == AddonHost.ArcDps ? "Not available with ArcDps. RTAPI requires Raidcore Nexus." : "Not detected. Install the RTAPI Nexus addon for real-time camera and character positions.")
            };
        }

        private FeatureStatus GetAddonStatus(bool connected) {
            const string NAME = "BhudLens Addon";

            if (!BlishInternals.IsSupported) return new FeatureStatus(NAME, IndicatorState.Warning,  "This version of Blish HUD isn't supported.");
            if (_block == null)              return new FeatureStatus(NAME, IndicatorState.Inactive, "Waiting for Guild Wars 2.");

            if (_mismatchedVersion > IpcConstants.IPC_VERSION) return new FeatureStatus(NAME, IndicatorState.Warning, "The addon running in Guild Wars 2 is newer than this module. Update BhudLens in Blish HUD's module settings, then restart Blish HUD.");
            if (_mismatchedVersion != 0)                       return new FeatureStatus(NAME, IndicatorState.Warning, "An older addon is running in Guild Wars 2. Update it below, then restart Guild Wars 2.");

            if (!connected) return new FeatureStatus(NAME, IndicatorState.Inactive, "The addon isn't running in Guild Wars 2. Install it below and load it with Raidcore Nexus or ArcDps.");

            uint version = _block.AddonVersion;
            return new FeatureStatus(NAME, IndicatorState.Active, $"Connected to BhudLens {version >> 16}.{(version >> 8) & 0xFF}.{version & 0xFF} through {(_block.AddonHost == AddonHost.Nexus ? "Raidcore Nexus" : "ArcDps")}.");
        }

        private FeatureStatus GetRenderingStatus(bool connected) {
            const string NAME = "In-Game Rendering";

            if (_unsupportedGpu)        return new FeatureStatus(NAME, IndicatorState.Warning,  "Not supported while Blish HUD and Guild Wars 2 run on different graphics cards. Blish HUD is shown in its overlay window.");
            if (!_enabledSetting.Value) return new FeatureStatus(NAME, IndicatorState.Inactive, "Disabled in settings. Blish HUD is shown in its overlay window.");
            if (!connected)             return new FeatureStatus(NAME, IndicatorState.Inactive, "Waiting for the BhudLens addon. Blish HUD is shown in its overlay window.");
            if (!_visibility.IsHidden)  return new FeatureStatus(NAME, IndicatorState.Inactive, "Waiting for the addon's first frame.");

            return new FeatureStatus(NAME, IndicatorState.Active, "Blish HUD is drawn inside Guild Wars 2.");
        }

        // Everything the settings view's status shows is derived from these, so it only refreshes when one changes.
        private readonly struct StatusInputs : IEquatable<StatusInputs> {

            public readonly InstallAction Action;
            public readonly bool          UnsupportedGpu;
            public readonly bool          HasBlock;
            public readonly bool          Connected;
            public readonly uint          MismatchedVersion;
            public readonly uint          AddonVersion;
            public readonly AddonHost     AddonHost;
            public readonly bool          Enabled;
            public readonly bool          Hidden;
            public readonly bool          GoodRender;
            public readonly bool          RealTime;
            public readonly bool          RealTimeEnabled;

            public StatusInputs(BhudLensModule module) {
                var block = module._block;

                this.Action            = module.GetInstallAction();
                this.UnsupportedGpu    = module._unsupportedGpu;
                this.HasBlock          = block != null;
                this.Connected         = block != null && block.IsAddonAlive;
                this.MismatchedVersion = module._mismatchedVersion;
                this.AddonVersion      = this.Connected ? block.AddonVersion : 0;
                this.AddonHost         = block?.AddonHost ?? default;
                this.Enabled           = module._enabledSetting.Value;
                this.Hidden            = module._visibility.IsHidden;
                this.GoodRender        = module._goodRenderAvailable;
                this.RealTime          = module._realTimeAvailable;
                this.RealTimeEnabled   = module._realTimeSetting.Value;
            }

            public bool Equals(StatusInputs other) {
                return this.Action            == other.Action
                    && this.UnsupportedGpu    == other.UnsupportedGpu
                    && this.HasBlock          == other.HasBlock
                    && this.Connected         == other.Connected
                    && this.MismatchedVersion == other.MismatchedVersion
                    && this.AddonVersion      == other.AddonVersion
                    && this.AddonHost         == other.AddonHost
                    && this.Enabled           == other.Enabled
                    && this.Hidden            == other.Hidden
                    && this.GoodRender        == other.GoodRender
                    && this.RealTime          == other.RealTime
                    && this.RealTimeEnabled   == other.RealTimeEnabled;
            }

        }

        private void UpdateStatus() {
            var status = new StatusInputs(this);
            if (_lastStatus.HasValue && _lastStatus.Value.Equals(status)) return;

            _lastStatus = status;
            this.StatusChanged?.Invoke();
        }

        #endregion

        protected override void Unload() {
            _mumbleOverride?.Dispose();

            GameService.Graphics.GraphicsDeviceManager.DeviceReset -= GraphicsDeviceManagerOnDeviceReset;

            if (_component != null) {
                _component.Game.Components.Remove(_component);
                _component.Dispose();
                _component = null;
            }

            CloseBlock();

            _bracket?.Dispose();
            _bracket = null;

            _depthCapture?.Dispose();
            _depthWrites?.Dispose();

            _visibility.Dispose();
            _installer?.Cleanup();
        }

    }
}
