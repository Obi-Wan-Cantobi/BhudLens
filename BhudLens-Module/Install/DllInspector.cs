using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BhudLens.Install {

    internal sealed class DllInfo {

        public string          Path        { get; set; }
        public HashSet<string> Exports     { get; set; } = new HashSet<string>(StringComparer.Ordinal);
        public string          ProductName { get; set; }
        public Version         FileVersion { get; set; }
        public int             IpcVersion  { get; set; }
        public string          Hash        { get; set; }
        public uint            BuildStamp  { get; set; }
        public bool            IsNexus     { get; set; }

        public bool IsD3D11Proxy => this.Exports.Contains("D3D11CreateDevice");

        // Earlier versions also built ArcDps extensions (get_init_addr); those copies are found so they can be disabled.
        public bool IsBhudLens   => string.Equals(this.ProductName, "BhudLens", StringComparison.Ordinal)
                                 && (this.Exports.Contains("GetAddonDef") || this.Exports.Contains("get_init_addr"));

    }

    // Identifies DLLs by what they export rather than by name, as loaders and addons are often renamed.
    // Based on the detection in https://github.com/cheahjs/gw2-addon-setup-debug.
    internal static class DllInspector {

        private static readonly byte[] NexusMarker = Encoding.ASCII.GetBytes("https://api.raidcore.gg");
        private static readonly Regex  IpcPattern  = new Regex(@"BhudLens IPC (\d+)", RegexOptions.Compiled);

        private static readonly Dictionary<string, (long Length, DateTime Modified, DllInfo Info)> _cache = new Dictionary<string, (long, DateTime, DllInfo)>(StringComparer.OrdinalIgnoreCase);

        public static DllInfo Inspect(string path) {
            try {
                var file = new FileInfo(path);
                if (!file.Exists) return null;

                if (_cache.TryGetValue(path, out var cached) && cached.Length == file.Length && cached.Modified == file.LastWriteTimeUtc) {
                    return cached.Info;
                }

                byte[] data = File.ReadAllBytes(path);
                var    info = new DllInfo() { Path = path };

                ReadHeaders(data, info);

                var version = FileVersionInfo.GetVersionInfo(path);
                info.ProductName = version.ProductName;
                info.FileVersion = new Version(version.FileMajorPart, version.FileMinorPart, version.FileBuildPart, version.FilePrivatePart);

                var ipc = IpcPattern.Match(version.Comments ?? "");
                info.IpcVersion = ipc.Success ? int.Parse(ipc.Groups[1].Value) : 0;

                info.IsNexus = info.IsD3D11Proxy && Contains(data, NexusMarker);

                using (var sha = SHA256.Create()) {
                    info.Hash = Convert.ToBase64String(sha.ComputeHash(data));
                }

                _cache[path] = (file.Length, file.LastWriteTimeUtc, info);

                return info;
            } catch (Exception) {
                return null;
            }
        }

        private static void ReadHeaders(byte[] data, DllInfo info) {
            HashSet<string> exports = info.Exports;

            if (data.Length < 0x40 || data[0] != 'M' || data[1] != 'Z') return;

            int pe = BitConverter.ToInt32(data, 0x3C);
            if (pe <= 0 || pe + 24 > data.Length || BitConverter.ToUInt32(data, pe) != 0x00004550) return;

            info.BuildStamp = BitConverter.ToUInt32(data, pe + 8);

            int sectionCount   = BitConverter.ToUInt16(data, pe + 6);
            int optionalSize   = BitConverter.ToUInt16(data, pe + 20);
            int optionalHeader = pe + 24;
            if (optionalHeader + 2 > data.Length) return;

            ushort magic         = BitConverter.ToUInt16(data, optionalHeader);
            int    dataDirectory = optionalHeader + (magic == 0x20B ? 112 : 96);
            if (dataDirectory + 8 > data.Length) return;

            uint exportRva = BitConverter.ToUInt32(data, dataDirectory);
            if (exportRva == 0) return;

            int sections = optionalHeader + optionalSize;

            int RvaToOffset(uint rva) {
                for (int i = 0; i < sectionCount; i++) {
                    int section = sections + i * 40;
                    if (section + 40 > data.Length) return -1;

                    uint virtualAddress = BitConverter.ToUInt32(data, section + 12);
                    uint virtualSize    = Math.Max(BitConverter.ToUInt32(data, section + 8), BitConverter.ToUInt32(data, section + 16));
                    uint rawPointer     = BitConverter.ToUInt32(data, section + 20);

                    if (rva >= virtualAddress && rva < virtualAddress + virtualSize) {
                        long offset = rawPointer + (rva - virtualAddress);
                        return offset < data.Length ? (int)offset : -1;
                    }
                }

                return -1;
            }

            int exportDirectory = RvaToOffset(exportRva);
            if (exportDirectory < 0 || exportDirectory + 40 > data.Length) return;

            int nameCount = (int)Math.Min(BitConverter.ToUInt32(data, exportDirectory + 24), 65536);
            int names     = RvaToOffset(BitConverter.ToUInt32(data, exportDirectory + 32));
            if (names < 0) return;

            for (int i = 0; i < nameCount && names + i * 4 + 4 <= data.Length; i++) {
                int name = RvaToOffset(BitConverter.ToUInt32(data, names + i * 4));
                if (name < 0) continue;

                int end = Array.IndexOf(data, (byte)0, name);
                if (end > name) {
                    exports.Add(Encoding.ASCII.GetString(data, name, end - name));
                }
            }
        }

        private static bool Contains(byte[] data, byte[] pattern) {
            for (int i = Array.IndexOf(data, pattern[0]); i >= 0 && i <= data.Length - pattern.Length; i = Array.IndexOf(data, pattern[0], i + 1)) {
                int j = 1;
                while (j < pattern.Length && data[i + j] == pattern[j]) j++;
                if (j == pattern.Length) return true;
            }

            return false;
        }

    }
}
