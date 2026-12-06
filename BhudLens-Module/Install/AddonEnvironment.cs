using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Blish_HUD;
using Microsoft.Win32;

namespace BhudLens.Install {

    // Where Raidcore Nexus is, the directory it loads addons from, and every copy of the BhudLens addon a loader could
    // pick up, including ones installed for ArcDps by earlier versions. Proxy locations follow
    // https://github.com/cheahjs/gw2-addon-setup-debug.
    internal sealed class AddonEnvironment {

        private static readonly Logger Logger = Logger.GetLogger<AddonEnvironment>();

        private static readonly string[] ProxyNames = { "d3d11.dll", "dxgi.dll", "msimg32.dll" };

        public string GameDirectory { get; private set; }

        public string NexusPath { get; private set; }

        public string AddonsDirectory => this.NexusPath == null ? null : Path.Combine(Path.GetDirectoryName(this.NexusPath), "addons");

        public List<DllInfo> Copies { get; } = new List<DllInfo>();

        public HashSet<string> LoadedModules { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool IsLoaded(DllInfo dll) => this.LoadedModules.Contains(dll.Path);

        public static AddonEnvironment Scan() {
            var environment = new AddonEnvironment() { GameDirectory = FindGameDirectory() };
            if (environment.GameDirectory == null) return environment;

            environment.ReadLoadedModules();
            environment.FindNexus();
            environment.FindCopies();

            return environment;
        }

        private static string FindGameDirectory() {
            string executable = GameService.GameIntegration.Gw2Instance.Gw2ExecutablePath;
            if (!string.IsNullOrEmpty(executable) && File.Exists(executable)) {
                return Path.GetDirectoryName(executable);
            }

            try {
                using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = root.OpenSubKey(@"SOFTWARE\ArenaNet\Guild Wars 2")) {
                    string path = key?.GetValue("Path") as string;

                    if (!string.IsNullOrEmpty(path)) {
                        if (File.Exists(path))      return Path.GetDirectoryName(path);
                        if (Directory.Exists(path)) return path;
                    }
                }
            } catch (Exception ex) {
                Logger.Debug(ex, "Failed to read the Guild Wars 2 install path from the registry.");
            }

            return null;
        }

        private void ReadLoadedModules() {
            var process = GameService.GameIntegration.Gw2Instance.Gw2Process;
            if (process == null) return;

            // Loaders and their addons all live under the game directory; the rest are system DLLs not worth inspecting.
            try {
                foreach (System.Diagnostics.ProcessModule module in process.Modules) {
                    if (module.FileName.StartsWith(this.GameDirectory, StringComparison.OrdinalIgnoreCase)) {
                        this.LoadedModules.Add(module.FileName);
                    }
                }
            } catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException) {
                Logger.Debug(ex, "Failed to read Guild Wars 2's loaded modules.");
            }
        }

        private void FindNexus() {
            var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string name in ProxyNames) {
                candidates.Add(Path.Combine(this.GameDirectory, name));
            }

            foreach (string chainload in SafeEnumerate(this.GameDirectory, "*_chainload.dll")) {
                candidates.Add(chainload);
            }

            // Loaders can sit anywhere the game was told to load them from; the loaded modules show where.
            foreach (string module in this.LoadedModules) {
                if (module.StartsWith(this.GameDirectory, StringComparison.OrdinalIgnoreCase)
                 && ProxyNames.Concat(new[] { "_chainload.dll" }).Any(name => module.EndsWith(name, StringComparison.OrdinalIgnoreCase))) {
                    candidates.Add(module);
                }
            }

            foreach (string candidate in candidates.Where(File.Exists)) {
                if (DllInspector.Inspect(candidate)?.IsNexus == true) {
                    this.NexusPath = candidate;
                    return;
                }
            }
        }

        // The game root and bin64 are where ArcDps loaded the copies earlier versions installed for it.
        private void FindCopies() {
            var directories = new[] {
                                  this.AddonsDirectory,
                                  Path.Combine(this.GameDirectory, "addons"),
                                  this.GameDirectory,
                                  Path.Combine(this.GameDirectory, "bin64")
                              }.Where(directory => directory != null)
                               .Distinct(StringComparer.OrdinalIgnoreCase);

            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string directory in directories) {
                foreach (string dll in SafeEnumerate(directory, "*.dll")) {
                    paths.Add(dll);
                }
            }

            foreach (string module in this.LoadedModules) {
                paths.Add(module);
            }

            foreach (string path in paths) {
                if (!IsBhudLensProduct(path)) continue;

                var dll = DllInspector.Inspect(path);
                if (dll != null && dll.IsBhudLens) {
                    this.Copies.Add(dll);
                }
            }
        }

        private static bool IsBhudLensProduct(string path) {
            try {
                return string.Equals(System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductName, "BhudLens", StringComparison.Ordinal);
            } catch (Exception) {
                return false;
            }
        }

        private static IEnumerable<string> SafeEnumerate(string directory, string pattern) {
            try {
                return Directory.Exists(directory)
                    ? Directory.GetFiles(directory, pattern, SearchOption.TopDirectoryOnly)
                    : Array.Empty<string>();
            } catch (Exception) {
                return Array.Empty<string>();
            }
        }

    }
}
