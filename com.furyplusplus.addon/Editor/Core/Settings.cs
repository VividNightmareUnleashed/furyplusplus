using UnityEditor;

namespace FuryPlusPlus {
    /** EditorPrefs-backed settings: per Editor user, never serialized into the avatar. */
    internal static class Settings {
        internal const string KeyPrefix = "com.furyplusplus.";
        internal const string MasterKey = KeyPrefix + "enabled";
        internal const string DetailedProfilingKey = KeyPrefix + "profiling.detailed";
        internal const string OnlineChecksKey = KeyPrefix + "onlineChecks";

        // Cached because Enabled is read at every phase boundary; refreshed on every write.
        private static bool? masterCache;

        internal static bool MasterEnabled {
            get {
                if (masterCache == null) masterCache = EditorPrefs.GetBool(MasterKey, true);
                return masterCache.Value;
            }
            set {
                masterCache = value;
                EditorPrefs.SetBool(MasterKey, value);
            }
        }

        /** Consent to the GitHub update and blocklist checks; null until the user has been asked. */
        internal static bool? OnlineChecks {
            get => EditorPrefs.HasKey(OnlineChecksKey) ? EditorPrefs.GetBool(OnlineChecksKey) : (bool?)null;
            set {
                if (value.HasValue) EditorPrefs.SetBool(OnlineChecksKey, value.Value);
                else EditorPrefs.DeleteKey(OnlineChecksKey);
            }
        }

        internal static bool DetailedProfiling {
            get => EditorPrefs.GetBool(DetailedProfilingKey, false);
            set => EditorPrefs.SetBool(DetailedProfilingKey, value);
        }

        internal static bool IsModuleEnabled(Module module) {
            return MasterEnabled && !BenchmarkForcesOff(module) && GetModulePref(module);
        }

        /** The stored toggle, ignoring the master switch and benchmark. */
        internal static bool GetModulePref(Module module) => EditorPrefs.GetBool(module.PrefKey, module.DefaultEnabled);

        internal static void SetModuleEnabled(Module module, bool value) => EditorPrefs.SetBool(module.PrefKey, value);

        internal static bool IsOptionEnabled(Module module, ModuleOption option) {
            return EditorPrefs.GetBool(option.KeyFor(module), option.Default);
        }

        internal static void SetOptionEnabled(Module module, ModuleOption option, bool value) {
            EditorPrefs.SetBool(option.KeyFor(module), value);
        }

        internal static string GetListOption(Module module, ModuleListOption option) {
            return EditorPrefs.GetString(option.KeyFor(module), "");
        }

        internal static void SetListOption(Module module, ModuleListOption option, string value) {
            EditorPrefs.SetString(option.KeyFor(module), value ?? "");
        }

        /**
         * While a stock benchmark is armed, every module except the profiler reads as off, so the
         * next bake measures stock VRCFury with the same profiling overhead. Only when the profiler
         * can finish the benchmark and clear the flag; otherwise the flag would disable every bake.
         */
        private static bool BenchmarkForcesOff(Module module) {
            if (module is ProfilingModule) return false;
            // The measured build is over; the rest of its preprocess chain stays stock too.
            if (BakeHistory.StockTailActive) return true;
            if (!BakeHistory.BenchmarkPending) return false;
            var profiling = ProfilingModule.Instance;
            return profiling != null && ModuleRegistry.IsActive(profiling) && GetModulePref(profiling);
        }

        /** Delete every module and option override so the recommended defaults apply again. */
        internal static void RestoreRecommended() {
            MasterEnabled = true;
            foreach (var module in ModuleRegistry.All) {
                EditorPrefs.DeleteKey(module.PrefKey);
                foreach (var option in module.Options) EditorPrefs.DeleteKey(option.KeyFor(module));
                foreach (var option in module.ListOptions) EditorPrefs.DeleteKey(option.KeyFor(module));
            }
            EditorPrefs.DeleteKey(DetailedProfilingKey);
            BakeHistory.BenchmarkPending = false;
        }

        /** Turn every module off; the master switch stays on. */
        internal static void DisableAllModules() {
            foreach (var module in ModuleRegistry.All) SetModuleEnabled(module, false);
        }
    }
}
