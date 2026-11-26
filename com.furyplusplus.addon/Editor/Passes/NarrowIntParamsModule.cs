using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using UnityEditor;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace FuryPlusPlus {
    /**
     * Narrows synced Ints whose whole observable usage is 0/1 to Bool, reclaiming 7 bits each.
     * Only the expression parameter changes: VRChat casts an expression Bool into Int/Float
     * animator parameters. Closed world, any unrecognized usage disqualifies (see
     * ParamUsageIndex.ParamDetail). Runs after the unused-param strip in FppPostBuildHook.
     */
    internal sealed class NarrowIntParamsModule : Module<NarrowIntParamsModule> {
        internal override string Id => "narrowIntParams";
        internal override string DisplayName => "Narrow 0/1 Ints to Bools";
        internal override ModuleKind Kind => ModuleKind.Pass;
        internal override string SettingsGroup => "Synced parameters";
        internal override string Description =>
            "Synced Ints that only ever hold 0 or 1 become Bools, saving 7 bits each. Uses the " +
            "keep-list of \"Strip unused synced parameters\".";
        internal override string Details =>
            "Only the expression parameter changes; VRChat casts it into the animator.";

        // Shares the strip pass's reflection surface.
        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            StripUnusedParamsPass.Resolve();
        }

        internal override string ReportStats() => NarrowIntParamsPass.LastStats;
        internal override void ResetStats() { NarrowIntParamsPass.LastStats = null; NarrowIntParamsPass.LastBits = 0; }

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) {
            if (analysis?.NarrowableInts > 0) {
                return ($"−{analysis.Value.NarrowableInts * 7} sync bits",
                    $"{Count(analysis.Value.NarrowableInts, "0/1 Int parameter")} can become Bools (7 bits each).");
            }
            return NarrowIntParamsPass.LastBits > 0
                ? ($"−{NarrowIntParamsPass.LastBits} sync bits last bake", NarrowIntParamsPass.LastStats)
                : ((string, string)?)null;
        }
    }

    internal static class NarrowIntParamsPass {
        internal static string LastStats;
        internal static int LastBits;

        internal enum Verdict {
            Eligible,
            Ineligible,
            /** Reads but no menu or driver writes: an external OSC app may send typed Ints. */
            OscSuspect
        }

        /**
         * The one narrowing rule: Run applies it to the built avatar and Estimators projects it
         * onto the unbaked one, so the settings-window numbers cannot drift from the pass.
         */
        internal static Verdict Classify(
            VRCExpressionParameters.Parameter parameter,
            ParamUsageIndex index,
            List<Regex> keepGlobs
        ) {
            if (parameter == null || !parameter.networkSynced) return Verdict.Ineligible;
            if (parameter.valueType != VRCExpressionParameters.ValueType.Int) return Verdict.Ineligible;
            // A custom width or signedness is a deliberate wire format, and the 7-bit saving assumes 8 bits.
            if (!ParameterEncoding.IsStandard(parameter)) return Verdict.Ineligible;
            if (string.IsNullOrEmpty(parameter.name)) return Verdict.Ineligible;
            if (parameter.defaultValue != 0 && parameter.defaultValue != 1) return Verdict.Ineligible;
            if (keepGlobs.Any(glob => glob.IsMatch(parameter.name))) return Verdict.Ineligible;
            if (index.DynamicsParams.Contains(parameter.name)) return Verdict.Ineligible;

            index.Details.TryGetValue(parameter.name, out var detail);
            if (index.Reads.Contains(parameter.name) && detail?.HasMenuControl != true && detail?.HasDriverWrite != true) {
                return Verdict.OscSuspect;
            }
            if (detail != null && (detail.UsedAsPuppet || detail.MenuValueOtherThanOne
                                   || detail.HasUnsupportedCondition || detail.DriverNonBinaryWrite
                                   || detail.AapTarget)) {
                return Verdict.Ineligible;
            }
            return Verdict.Eligible;
        }

        internal static List<string> Run(VRCAvatarDescriptor descriptor, ParamUsageIndex index) {
            var paramsAsset = descriptor.expressionParameters;
            var narrowed = new List<string>();
            var oscSuspects = new List<string>();
            if (paramsAsset == null || paramsAsset.parameters == null) return narrowed;

            var keepGlobs = StripUnusedParamsModule.CurrentKeepGlobs();
            foreach (var parameter in paramsAsset.parameters) {
                var verdict = Classify(parameter, index, keepGlobs);
                if (verdict == Verdict.OscSuspect) oscSuspects.Add(parameter.name);
                if (verdict != Verdict.Eligible) continue;
                parameter.valueType = VRCExpressionParameters.ValueType.Bool;
                parameter.defaultValue = parameter.defaultValue != 0 ? 1 : 0;
                narrowed.Add(parameter.name);
            }

            if (narrowed.Count > 0) {
                EditorUtility.SetDirty(paramsAsset);
                Log.Info($"Narrowed {narrowed.Count} Int parameter(s) to Bool, reclaiming " +
                         $"{narrowed.Count * 7} bits: {string.Join(", ", narrowed)}");
            }
            if (oscSuspects.Count > 0) {
                Log.Info("Skipped possible OSC-driven Int parameter(s) (reads but no menu/driver " +
                         "writes): " + string.Join(", ", oscSuspects) +
                         " — add to the keep-list to silence this.");
            }
            LastBits = narrowed.Count * 7;
            LastStats = narrowed.Count == 0 ? null : $"narrowed={narrowed.Count} bits={narrowed.Count * 7}";
            return narrowed;
        }
    }
}
