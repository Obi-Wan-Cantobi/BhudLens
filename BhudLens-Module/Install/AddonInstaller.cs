using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Blish_HUD;
using Blish_HUD.Modules.Managers;
using BhudLens.Ipc;

namespace BhudLens.Install {

    internal enum InstallState {
        Unknown,
        NoLoader,
        NotInstalled,
        Outdated,
        IncompatibleNewer,
        UpToDate
    }

    internal sealed class AddonInstaller {

        private static readonly Logger Logger = Logger.GetLogger<AddonInstaller>();

        private const string ADDON_REF_PATH     = "BhudLens.dll";
        private const string NEXUS_FILE_NAME    = "BhudLens.dll";
        private const string ARCDPS_FILE_NAME   = "arcdps_bhudlens.dll";
        private const string REPLACED_EXTENSION = ".old";

        // A scan's results are published together, so the main thread never sees half of one.
        private sealed class ScanResult {

            public AddonEnvironment       Environment;
            public InstallState           State;
            public AddonLoader            Loader;
            public string                 TargetPath;
            public DllInfo                Installed;
            public IReadOnlyList<DllInfo> Extras = Array.Empty<DllInfo>();

        }

        private readonly ContentsManager _contents;
        private readonly object          _sync = new object();

        private volatile ScanResult _result = new ScanResult();

        private DllInfo _bundled;
        private string  _bundledPath;

        private Task _refreshTask = Task.CompletedTask;
        private bool _refreshPending;

        public AddonEnvironment Environment => _result.Environment;

        public InstallState State      => _result.State;
        public AddonLoader  Loader     => _result.Loader;
        public string       TargetPath => _result.TargetPath;
        public DllInfo      Installed  => _result.Installed;

        public IReadOnlyList<DllInfo> Extras => _result.Extras;

        public Version BundledVersion => _bundled?.FileVersion;

        public AddonInstaller(ContentsManager contents) {
            _contents = contents;
        }

        // Scanning reads every DLL a loader could pick up, which takes a few hundred milliseconds, so it stays off the
        // main thread. Requests made while one runs are folded into a single follow-up scan.
        public void RefreshInBackground(Action completed) {
            lock (_sync) {
                if (!_refreshTask.IsCompleted) {
                    _refreshPending = true;
                    return;
                }

                _refreshTask = Task.Run(() => {
                    do {
                        lock (_sync) _refreshPending = false;

                        try {
                            Refresh();
                        } catch (Exception ex) {
                            Logger.Warn(ex, "Failed to scan for the BhudLens addon.");
                        }
                    } while (IsRefreshPending());

                    GameService.Overlay.QueueMainThreadUpdate(_ => completed?.Invoke());
                });
            }
        }

        private bool IsRefreshPending() {
            lock (_sync) return _refreshPending;
        }

        public void Refresh() {
            lock (_sync) {
                RefreshCore();
            }
        }

        private void RefreshCore() {
            Scan();

            // Only one copy can be active, so any other a loader would pick up is disabled straight away.
            if (this.Extras.Count == 0) return;

            foreach (var extra in this.Extras) {
                try {
                    Disable(extra.Path);
                    Logger.Info("Disabled a duplicate BhudLens addon at {0}.", extra.Path);
                } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                    Logger.Warn(ex, "Failed to disable the duplicate BhudLens addon at {0}.", extra.Path);
                }
            }

            Scan();
        }

        private void Scan() {
            var result = new ScanResult() { Environment = AddonEnvironment.Scan() };

            ScanInto(result);

            _result = result;
        }

        private void ScanInto(ScanResult result) {
            var environment = result.Environment;
            if (environment.GameDirectory == null) return;

            EnsureBundled();

            foreach (var copy in environment.Copies) {
                CleanupReplaced(copy.Path);
            }

            // Nexus is preferred: gw2-good-render and RTAPI both need it.
            var loader = environment.Nexus ?? environment.ArcDps;

            // The copy the game has loaded is the one to manage, wherever it is; then one the chosen loader would load.
            var installed = environment.Copies.FirstOrDefault(environment.IsLoaded)
                         ?? environment.Copies.FirstOrDefault(copy => loader != null && environment.GetLoaderFor(copy) == loader.Kind);

            if (installed != null) {
                result.Installed  = installed;
                result.TargetPath = installed.Path;
                result.Loader     = environment.GetLoaderFor(installed);
            } else if (loader != null) {
                result.Loader     = loader.Kind;
                result.TargetPath = Path.Combine(loader.SearchDirectories[0], loader.Kind == AddonLoader.Nexus ? NEXUS_FILE_NAME : ARCDPS_FILE_NAME);
            }

            // Nexus updates the addon from its releases, so a copy with a newer protocol means this module is behind: it's
            // never disabled or replaced, the module has to be updated instead.
            result.Extras = environment.Copies.Where(copy => !string.Equals(copy.Path, result.TargetPath, StringComparison.OrdinalIgnoreCase)
                                                          && !IsNewer(copy)).ToList();

            if (result.TargetPath == null) {
                result.State = InstallState.NoLoader;
            } else if (environment.Copies.Any(IsNewer)) {
                result.State = InstallState.IncompatibleNewer;
            } else if (installed == null) {
                result.State = InstallState.NotInstalled;
            } else if (_bundled != null && installed.Hash == _bundled.Hash) {
                result.State = InstallState.UpToDate;
            } else if (IsOutdated(installed)) {
                result.State = InstallState.Outdated;
            } else {
                result.State = InstallState.UpToDate;
            }
        }

        private static bool IsNewer(DllInfo copy) {
            return copy.IpcVersion > IpcConstants.IPC_VERSION;
        }

        // An addon speaking this module's protocol with a higher version is a compatible newer build, so it's kept.
        private bool IsOutdated(DllInfo installed) {
            if (_bundled == null) return false;
            if (installed.IpcVersion < IpcConstants.IPC_VERSION) return true;

            return installed.Hash != _bundled.Hash && installed.FileVersion <= _bundled.FileVersion;
        }

        public bool Install(out string message) {
            lock (_sync) {
                return InstallCore(out message);
            }
        }

        private bool InstallCore(out string message) {
            RefreshCore();

            if (this.TargetPath == null) {
                message = "Neither Raidcore Nexus nor ArcDps was found in the Guild Wars 2 directory.";
                return false;
            }

            if (this.State == InstallState.IncompatibleNewer) {
                message = "A newer addon is installed. Update BhudLens in Blish HUD's module settings instead.";
                return false;
            }

            if (_bundledPath == null) {
                message = "The bundled BhudLens addon could not be read from the module.";
                return false;
            }

            bool replacedLoaded = false;

            try {
                if (this.State != InstallState.UpToDate) {
                    Directory.CreateDirectory(Path.GetDirectoryName(this.TargetPath));
                    replacedLoaded = WriteAddon(this.TargetPath);
                }
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                Logger.Warn(ex, "Failed to install the addon to {0}.", this.TargetPath);
                message = ex is UnauthorizedAccessException
                    ? "Access to the Guild Wars 2 directory was denied."
                    : "The addon could not be written. Check the Blish HUD log for details.";
                return false;
            }

            bool restart = replacedLoaded || this.Environment.Copies.Any(this.Environment.IsLoaded);

            RefreshCore();

            message = restart
                ? "Done. Restart Guild Wars 2 to load the new addon."
                : this.Loader == AddonLoader.Nexus
                    ? "Installed. Enable BhudLens in the Nexus addon library, or restart Guild Wars 2."
                    : "Installed. Restart Guild Wars 2 for ArcDps to load BhudLens.";

            return true;
        }

        // A loaded DLL can't be overwritten but can be renamed, so the running copy is moved aside to a name
        // neither loader picks up and the new one takes its place. Returns whether a loaded copy was replaced.
        private bool WriteAddon(string targetPath) {
            try {
                File.Copy(_bundledPath, targetPath, true);
                return false;
            } catch (IOException) when (File.Exists(targetPath)) { /* In use, replace below */ }

            string replacedPath = Disable(targetPath);

            try {
                File.Copy(_bundledPath, targetPath, false);
            } catch (Exception) {
                File.Move(replacedPath, targetPath);
                throw;
            }

            return true;
        }

        private static string Disable(string path) {
            string replacedPath = $"{path}.{DateTime.Now:yyyyMMddHHmmss}{REPLACED_EXTENSION}";
            File.Move(path, replacedPath);
            return replacedPath;
        }

        private static void CleanupReplaced(string path) {
            string directory = Path.GetDirectoryName(path);
            if (directory == null || !Directory.Exists(directory)) return;

            try {
                foreach (string replaced in Directory.EnumerateFiles(directory, Path.GetFileName(path) + ".*" + REPLACED_EXTENSION)) {
                    try {
                        File.Delete(replaced);
                    } catch (Exception) { /* Still loaded until the game restarts */ }
                }
            } catch (Exception ex) {
                Logger.Debug(ex, "Failed to clean up replaced addons in {0}.", directory);
            }
        }

        public string GetRelativePath(string path) {
            string root = this.Environment?.GameDirectory;
            if (root == null || path == null || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return path;

            return path.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar);
        }

        private void EnsureBundled() {
            if (_bundledPath != null) return;

            try {
                string path = Path.Combine(Path.GetTempPath(), $"BhudLens.{Process.GetCurrentProcess().Id}.dll");

                using (var source = _contents.GetFileStream(ADDON_REF_PATH)) {
                    if (source == null) return;

                    using (var destination = File.Create(path)) {
                        source.CopyTo(destination);
                    }
                }

                _bundledPath = path;
                _bundled     = DllInspector.Inspect(path);
            } catch (Exception ex) {
                Logger.Warn(ex, "Failed to extract the bundled addon.");
            }
        }

        public void Cleanup() {
            if (_bundledPath == null) return;

            try {
                File.Delete(_bundledPath);
            } catch (Exception) { /* NOOP */ }

            _bundledPath = null;
        }

    }
}
