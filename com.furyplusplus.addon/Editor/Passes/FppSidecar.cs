using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * Cross-platform decision record. Desktop uploads persist which parameters FuryPlusPlus
     * changed and the compressor inputs; mobile builds (which replay the desktop layout through
     * VRCFury) recompute and compare, and any divergence fails the build instead of desyncing.
     * Never touches VRCFury's own sync file.
     */
    internal static class FppSidecar {
        // Field names and order are the file format.
        [Serializable]
        private class SavedData {
            public string addonVersion;
            public int algorithmVersion;
            public List<string> strippedParams = new List<string>();
            public List<string> narrowedParams = new List<string>();
            // Absent in v1 files, so they default to "features off", which those uploads were.
            public bool compressorLanePacking;
            public string compressorSub8List = "";
            public int compressorAlgoVersion;
        }

        internal const int AlgorithmVersion = 1;

        /** Bump when the lane-packing/sub-8 batch geometry changes shape. */
        internal const int CompressorAlgoVersion = 1;

        internal static string SidecarDirectoryOverride;
        internal static string VrcfuryDesktopDirectoryOverride;

        private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        private static string DirPath => SidecarDirectoryOverride ?? Path.Combine(LocalAppData, "FuryPlusPlus", "SyncData");
        private static string VrcfuryDesktopDirPath =>
            VrcfuryDesktopDirectoryOverride ?? Path.Combine(LocalAppData, "VRCFury", "DesktopSyncData");

        private static string FileFor(string blueprintId) {
            var valid = !string.IsNullOrWhiteSpace(blueprintId)
                        && blueprintId != "."
                        && blueprintId != ".."
                        && !Path.IsPathRooted(blueprintId)
                        && blueprintId.IndexOf('/') < 0
                        && blueprintId.IndexOf('\\') < 0
                        && blueprintId.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
            return valid ? Path.Combine(DirPath, blueprintId + ".json") : null;
        }

        /**
         * The only state besides the replayed decision that the compressor geometry depends on,
         * so it must match between the desktop and mobile build.
         */
        private static (bool LanePacking, string Sub8List) CurrentCompressorInputs() {
            var sub8List = ModuleRegistry.IsOn(CompressorSub8Module.Instance)
                ? Globs.Normalize(Settings.GetListOption(CompressorSub8Module.Instance, CompressorSub8Module.PrecisionList))
                : "";
            return (ModuleRegistry.IsOn(CompressorLanePackingModule.Instance), sub8List);
        }

        private static List<string> Sorted(IEnumerable<string> names) {
            return (names ?? Enumerable.Empty<string>()).OrderBy(name => name, StringComparer.Ordinal).ToList();
        }

        internal static void SaveDesktopDecision(string blueprintId, IEnumerable<string> strippedParams,
            IEnumerable<string> narrowedParams) {
            var file = FileFor(blueprintId);
            if (file == null) {
                if (!string.IsNullOrEmpty(blueprintId)) {
                    Log.Warn("Could not save cross-platform sync data: invalid blueprint ID.");
                }
                return;
            }
            try {
                Directory.CreateDirectory(DirPath);
                var compressor = CurrentCompressorInputs();
                File.WriteAllText(file, JsonUtility.ToJson(new SavedData {
                    addonVersion = Versions.FuryPlusPlus,
                    algorithmVersion = AlgorithmVersion,
                    strippedParams = Sorted(strippedParams),
                    narrowedParams = Sorted(narrowedParams),
                    compressorLanePacking = compressor.LanePacking,
                    compressorSub8List = compressor.Sub8List,
                    compressorAlgoVersion = CompressorAlgoVersion
                }, true));
            } catch (Exception e) {
                Log.Warn("Could not save cross-platform sync data: " + e.Message);
            }
        }

        /**
         * False (with an error) when an existing desktop record cannot prove that this mobile
         * build derives the same layout; the caller must fail the build.
         */
        internal static bool VerifyMobileDecision(
            string blueprintId,
            IEnumerable<string> strippedParams,
            out string error,
            IEnumerable<string> narrowedParams = null
        ) {
            error = null;
            if (string.IsNullOrEmpty(blueprintId)) return true;
            var file = FileFor(blueprintId);
            if (file == null) {
                error = "FuryPlusPlus cannot verify cross-platform sync data because the avatar " +
                        "has an invalid blueprint ID. Reattach or upload the avatar blueprint first.";
                return false;
            }

            SavedData saved;
            try {
                if (!File.Exists(file)) return VerifyAgainstStockDesktop(blueprintId, strippedParams, narrowedParams, out error);
                saved = JsonUtility.FromJson<SavedData>(File.ReadAllText(file));
            } catch (Exception e) {
                error = "FuryPlusPlus cross-platform sync data could not be read safely: " + e.Message +
                        ". Re-upload the desktop version before building for mobile.";
                return false;
            }
            if (saved == null) {
                error = "FuryPlusPlus cross-platform sync data is invalid. Re-upload the desktop " +
                        "version before building for mobile.";
                return false;
            }
            if (saved.algorithmVersion != AlgorithmVersion) {
                error = $"FuryPlusPlus sync data for this avatar was written by a different " +
                        $"algorithm version ({saved.algorithmVersion} vs {AlgorithmVersion}). " +
                        "Re-upload the desktop version first, then build for mobile.";
                return false;
            }
            if (!SetsMatch(saved.strippedParams, strippedParams, "un-synced", out error)) return false;
            if (!SetsMatch(saved.narrowedParams, narrowedParams, "narrowed", out error)) return false;

            // Compressor inputs only matter when VRCFury's desktop sync file marked params compressed.
            if (!TryReadVrcfuryDesktopCompression(blueprintId, out var vrcfuryCompresses, out error)) return false;
            if (!vrcfuryCompresses) return true;
            var current = CurrentCompressorInputs();
            var savedSub8 = saved.compressorSub8List ?? "";
            if (saved.compressorLanePacking != current.LanePacking
                || savedSub8 != current.Sub8List
                || (saved.compressorLanePacking || savedSub8 != "")
                   && saved.compressorAlgoVersion != CompressorAlgoVersion) {
                error = "FuryPlusPlus compressor settings differ between the desktop upload and " +
                        "this mobile build — the two platforms would derive different sync " +
                        "layouts and desync. Desktop: lanePacking=" + saved.compressorLanePacking +
                        $", sub8List='{savedSub8}' (algo v{saved.compressorAlgoVersion}). " +
                        $"This build: lanePacking={current.LanePacking}, sub8List='{current.Sub8List}' " +
                        $"(algo v{CompressorAlgoVersion}). Match the settings, re-upload desktop " +
                        "first, then build for mobile.";
                return false;
            }
            return true;
        }

        /**
         * No Fury++ record: the desktop version was uploaded without Fury++ (or on another computer,
         * where VRCFury has no desktop file to align with either). With a VRCFury desktop file
         * present, this mobile build must not change the sync layout.
         */
        private static bool VerifyAgainstStockDesktop(string blueprintId, IEnumerable<string> strippedParams,
            IEnumerable<string> narrowedParams, out string error) {
            error = null;
            if (!File.Exists(Path.Combine(VrcfuryDesktopDirPath, blueprintId + ".json"))) return true;
            if (!TryReadVrcfuryDesktopCompression(blueprintId, out var vrcfuryCompresses, out error)) return false;

            var changes = new List<string>();
            var stripped = Sorted(strippedParams);
            var narrowed = Sorted(narrowedParams);
            if (stripped.Count > 0) changes.Add("un-syncs " + string.Join(", ", stripped));
            if (narrowed.Count > 0) changes.Add("narrows " + string.Join(", ", narrowed) + " to Bool");
            var compressor = CurrentCompressorInputs();
            if (vrcfuryCompresses && (compressor.LanePacking || compressor.Sub8List != "")) {
                changes.Add("packs compressed parameters differently");
            }
            if (changes.Count == 0) return true;
            error = "The desktop version of this avatar was uploaded without FuryPlusPlus, but this mobile build "
                    + string.Join(" and ", changes) + ", so the two platforms would desync. Upload the desktop "
                    + "version again with FuryPlusPlus, then build for mobile.";
            return false;
        }

        /** False (with an error) when VRCFury's desktop sync file exists but cannot be trusted. */
        private static bool TryReadVrcfuryDesktopCompression(string blueprintId, out bool compressed, out string error) {
            compressed = false;
            error = null;
            try {
                var path = Path.Combine(VrcfuryDesktopDirPath, blueprintId + ".json");
                if (!File.Exists(path) || TryParseVrcfuryCompression(File.ReadAllText(path), out compressed)) return true;
                error = "VRCFury desktop sync data is invalid, so FuryPlusPlus cannot safely " +
                        "verify the compressor layout. Re-upload the desktop version before " +
                        "building for mobile.";
                return false;
            } catch (Exception e) {
                error = "VRCFury desktop sync data could not be read safely: " + e.Message +
                        ". Re-upload the desktop version before building for mobile.";
                return false;
            }
        }

        /**
         * Newer VRCFury lists compressed names at the top level (`compressed`) beside plain
         * declarations; older files flag each entry of `parameters`. Anything else is rejected.
         */
        internal static bool TryParseVrcfuryCompression(string json, out bool compressed) {
            compressed = false;
            if (string.IsNullOrWhiteSpace(json)) return false;
            try {
                var data = JObject.Parse(json,
                    new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (data.TryGetValue("compressed", out var compressedNames)) {
                    if (!(compressedNames is JArray names) || !(data["parameters"] is JArray)) return false;
                    if (names.Any(name => name.Type != JTokenType.String || string.IsNullOrEmpty((string)name))) return false;
                    compressed = names.Count > 0;
                    return true;
                }
                if (!(data["parameters"] is JArray parameters)) return false;
                foreach (var parameter in parameters) {
                    if (!(parameter is JObject entry) || entry["compressed"]?.Type != JTokenType.Boolean) return false;
                    compressed |= (bool)entry["compressed"];
                }
                return true;
            } catch {
                return false;
            }
        }

        private static bool SetsMatch(
            List<string> desktop, IEnumerable<string> mobileSource, string what, out string error) {
            error = null;
            var mobile = Sorted(mobileSource);
            desktop = desktop ?? new List<string>();
            if (mobile.SequenceEqual(desktop)) return true;
            var desktopOnly = desktop.Except(mobile).ToList();
            var mobileOnly = mobile.Except(desktop).ToList();
            error = $"FuryPlusPlus {what}-parameter decisions differ between the desktop upload " +
                    "and this mobile build — uploading would desync the two platforms. " +
                    (desktopOnly.Count > 0 ? $"Desktop-only: {string.Join(", ", desktopOnly)}. " : "") +
                    (mobileOnly.Count > 0 ? $"Mobile-only: {string.Join(", ", mobileOnly)}. " : "") +
                    "Re-upload the desktop version first (same FuryPlusPlus settings on both).";
            return false;
        }
    }
}
