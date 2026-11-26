using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;

namespace FuryPlusPlus {
    internal enum ModuleState {
        /** Bootstrap has not run (or VRCFury is missing); nothing is patched. */
        NotInstalled,
        Installed,
        /** The installed VRCFury version is blocked; the module was not attempted. */
        Blocked,
        /** Install() threw; the module is off until the next script reload. */
        Failed
    }

    internal static class ModuleRegistry {
        /**
         * Install order is semantic: shared compat areas resolve before their dependents,
         * several prefixes on one method run in patch order, and post-build hooks fire in
         * install order. Never auto-discover.
         */
        internal static readonly Module[] All = {
            new ProfilingModule(),
            // Speed
            new ArmatureConstraintIndexModule(),
            new ArmaturePhysboneIndexModule(),
            new ArmatureSkinIndexModule(),
            new ArmatureDestroyIndexModule(),
            new ArmatureDebugInfoModule(),
            new SpsMaterialProbeCacheModule(),
            new PlayModeSkipsModule(),
            new ProgressWindowThemeModule(),
            new CompressorMemoModule(),
            new BlendshapeBakeRewriteModule(),
            // Quality passes, in post-build hook order
            new StripUnusedParamsModule(),
            new FullScopeDbtModule(),
            new NoOpCurveStripModule(),
            new ClipDedupModule(),
            new OffSideEliminationModule(),
            // Toggle conversions run before DBT consolidation so their blendtree layers can merge.
            new ToggleSeparateLocalModule(),
            new ToggleFadeModule(),
            new DbtConsolidationModule(),
            new NarrowIntParamsModule(),
            // Compressor family; the first Install wins the shared scope patch
            new CompressorLanePackingModule(),
            new CompressorSolverModule(),
            new CompressorEligibilityModule(),
            new CompressorSub8Module(),
            // Experimental play-mode iteration, all default off. The bake-cache modules share
            // BakeChainAnchor and dispatch in install order: telemetry logs before replay skips.
            new PlayModeNoDiskSaveModule(),
            new BakeCacheDryRunModule(),
            new BakeCacheReplayModule(),
            new ProgressPumpModule(),
        };

        private static readonly Dictionary<string, (ModuleState State, string Message)> Statuses =
            new Dictionary<string, (ModuleState, string)>(StringComparer.Ordinal);

        internal static void InstallAll(Harmony harmony, VrcfuryCompat compat) {
            Statuses.Clear();
            var installed = 0;
            foreach (var module in All) {
                if (!compat.Allows(module)) {
                    Statuses[module.Id] = (ModuleState.Blocked, compat.BlockReason);
                    continue;
                }
                try {
                    module.Install(harmony, compat);
                    Statuses[module.Id] = (ModuleState.Installed, null);
                    installed++;
                } catch (Exception e) {
                    Statuses[module.Id] = (ModuleState.Failed, e.Message);
                    Log.Warn($"{module.DisplayName} disabled: {e.Message}");
                }
            }
            Log.Info($"Ready: {installed}/{All.Length} modules installed for VRCFury {compat.PackageVersion}.");
        }

        internal static (ModuleState State, string Message) GetStatus(Module module) {
            return Statuses.TryGetValue(module.Id, out var status) ? status : (ModuleState.NotInstalled, null);
        }

        internal static bool IsActive(Module module) => GetStatus(module).State == ModuleState.Installed;

        /** Installed for this domain load and switched on. Null-safe. */
        internal static bool IsOn(Module module) => module != null && IsActive(module) && module.Enabled;

        internal static Module Find(string id) => All.FirstOrDefault(module => module.Id == id);

        internal static void ResetStats() {
            foreach (var module in All) {
                try {
                    module.ResetStats();
                } catch (Exception e) {
                    Log.Warn($"{module.DisplayName}: could not reset its bake stats: {e.Message}");
                }
            }
        }

        /** Every module's state with its option states, for the profiler report. */
        internal static string DescribeStates() {
            var builder = new StringBuilder();
            foreach (var module in All) {
                if (builder.Length > 0) builder.Append(", ");
                var state = GetStatus(module).State;
                builder.Append(module.Id).Append('=')
                    .Append(state == ModuleState.Installed ? (module.Enabled ? "on" : "off") : state.ToString());
                AppendOptions(builder, module, _ => true, includeLists: false);
            }
            return builder.Length > 0 ? builder.ToString() : "(no modules)";
        }

        /**
         * The settings that can change bake output: the bake-cache config key. Quality and Pass
         * modules always count; Speed and Cosmetic modules count only through output-affecting
         * options or list settings, so a pure speed or cosmetic toggle never invalidates a snapshot.
         */
        internal static string DescribeOutputConfig() {
            var builder = new StringBuilder();
            foreach (var module in All) {
                var alwaysRelevant = module.Kind == ModuleKind.Quality || module.Kind == ModuleKind.Pass;
                if (!alwaysRelevant && module.ListOptions.Count == 0
                    && !module.Options.Any(option => option.AffectsBakeOutput)) continue;

                var on = IsOn(module);
                if (builder.Length > 0) builder.Append(", ");
                builder.Append(module.Id).Append('=').Append(on ? "on" : "off");
                if (on) AppendOptions(builder, module, option => alwaysRelevant || option.AffectsBakeOutput, includeLists: true);
            }
            return builder.Length > 0 ? builder.ToString() : "(no modules)";
        }

        private static void AppendOptions(StringBuilder builder, Module module, Func<ModuleOption, bool> include,
            bool includeLists) {
            var first = true;
            void Separator() {
                builder.Append(first ? '[' : ',');
                first = false;
            }
            foreach (var option in module.Options) {
                if (!include(option)) continue;
                Separator();
                builder.Append(option.Suffix).Append('=').Append(module.IsOn(option) ? "on" : "off");
            }
            if (includeLists) {
                foreach (var option in module.ListOptions) {
                    Separator();
                    builder.Append(option.Suffix).Append("='")
                        .Append(Globs.Normalize(Settings.GetListOption(module, option))).Append('\'');
                }
            }
            if (!first) builder.Append(']');
        }
    }
}
