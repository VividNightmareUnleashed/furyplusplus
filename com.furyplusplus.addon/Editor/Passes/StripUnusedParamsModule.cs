using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using UnityEditor;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace FuryPlusPlus {
    /**
     * Un-syncs expression parameters nothing on the finished avatar reads. The parameter is
     * never deleted: menus, saved state, OSC and local behavior keep working; only the remote
     * copy of a value nothing remote consumes is dropped. Runs in FppPostBuildHook.
     */
    internal sealed class StripUnusedParamsModule : Module<StripUnusedParamsModule> {
        internal static readonly ModuleOption KeepDynamicsParams = new ModuleOption(
            "keepDynamicsParams", "Keep PhysBone, Contact and Raycast parameters synced", false,
            "By default, dynamics outputs that nothing reads are un-synced too, as VRCFury " +
            "recommends. Turn this on if something outside the avatar needs them on remote " +
            "clients.");

        /** Shared with the Int-narrowing pass. */
        internal static readonly ModuleListOption KeepList = new ModuleListOption(
            "keepList", "Keep-list (never strip or narrow)",
            "Wildcard patterns separated by semicolons, for parameters to never strip or narrow. " +
            "Example: FT/*;OSCm/*");

        private static readonly ModuleOption[] AllOptions = { KeepDynamicsParams };
        private static readonly ModuleListOption[] AllListOptions = { KeepList };

        internal override string Id => "stripUnusedParams";
        internal override string DisplayName => "Strip unused synced parameters";
        internal override ModuleKind Kind => ModuleKind.Pass;
        internal override string SettingsGroup => "Synced parameters";
        internal override string Description =>
            "Un-syncs expression parameters that no controller reads. Menus, OSC and local " +
            "behavior are unchanged.";

        internal override IReadOnlyList<ModuleOption> Options => AllOptions;
        internal override IReadOnlyList<ModuleListOption> ListOptions => AllListOptions;

        // No patches: validates the surface the pass needs so it fails closed.
        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            StripUnusedParamsPass.Resolve();
        }

        internal override string ReportStats() => StripUnusedParamsPass.LastStats;
        internal override void ResetStats() { StripUnusedParamsPass.LastStats = null; StripUnusedParamsPass.LastBits = 0; }

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) {
            if (analysis?.StrippableBits > 0) {
                return ($"−{analysis.Value.StrippableBits} sync bits",
                    $"{Count(analysis.Value.StrippableParams, "unused synced parameter")} on the analyzed avatar.");
            }
            return StripUnusedParamsPass.LastBits > 0
                ? ($"−{StripUnusedParamsPass.LastBits} sync bits last bake", StripUnusedParamsPass.LastStats)
                : ((string, string)?)null;
        }

        internal static List<Regex> CurrentKeepGlobs() {
            return Globs.Parse(Settings.GetListOption(Instance, KeepList));
        }
    }

    internal static class StripUnusedParamsPass {
        internal static string LastStats;
        internal static int LastBits;

        internal enum KeepReason {
            /** Strippable. */
            None,
            NotEligible,
            Read,
            Dynamics,
            KeepList
        }

        internal static void Resolve() {
            AvatarPipelineCompat.DemandVrcfuryTestMarker();
            UploadCompat.DemandCore();
        }

        /**
         * The one strippability rule: Run applies it to the built avatar and Estimators projects
         * it onto the unbaked one, so the settings-window numbers cannot drift from the pass.
         */
        internal static KeepReason Classify(
            VRCExpressionParameters.Parameter parameter,
            ParamUsageIndex index,
            bool keepDynamics,
            List<Regex> keepGlobs
        ) {
            if (parameter == null || !parameter.networkSynced || string.IsNullOrEmpty(parameter.name)) {
                return KeepReason.NotEligible;
            }
            if (index.Reads.Contains(parameter.name)) return KeepReason.Read;
            if (keepDynamics && index.DynamicsParams.Contains(parameter.name)) return KeepReason.Dynamics;
            if (keepGlobs.Any(glob => glob.IsMatch(parameter.name))) return KeepReason.KeepList;
            return KeepReason.None;
        }

        /** Returns the stripped parameter names. */
        internal static List<string> Run(VRCAvatarDescriptor descriptor, ParamUsageIndex index) {
            var stripped = new List<string>();
            var paramsAsset = descriptor.expressionParameters;
            if (paramsAsset == null || paramsAsset.parameters == null) return stripped;

            var keepDynamics = StripUnusedParamsModule.Instance.IsOn(StripUnusedParamsModule.KeepDynamicsParams);
            var keepGlobs = StripUnusedParamsModule.CurrentKeepGlobs();
            var keptDynamics = 0;
            var bits = 0;
            foreach (var parameter in paramsAsset.parameters) {
                var reason = Classify(parameter, index, keepDynamics, keepGlobs);
                if (reason == KeepReason.Dynamics) keptDynamics++;
                if (reason != KeepReason.None) continue;
                parameter.networkSynced = false;
                stripped.Add(parameter.name);
                bits += ParameterEncoding.BitCost(parameter);
            }

            if (stripped.Count > 0) {
                EditorUtility.SetDirty(paramsAsset);
                Log.Info($"Stripped sync from {stripped.Count} unused parameter(s), reclaiming {bits} bits: " +
                         string.Join(", ", stripped));
            }
            LastBits = bits;
            LastStats = stripped.Count == 0
                ? null
                : $"stripped={stripped.Count} bits={bits}" + (keptDynamics > 0 ? $" keptDynamics={keptDynamics}" : "");
            return stripped;
        }
    }
}
