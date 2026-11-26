using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace FuryPlusPlus {
    /**
     * Appends user-listed synced params to the compressor's eligible set (stock only compresses
     * params it sees driven by menu controls), then re-optimizes the decision. Momentary params
     * are excluded because they change faster than the batch cadence can replicate: menu
     * Button params and driver-Add targets. Mobile replays the desktop decision.
     */
    internal sealed class CompressorEligibilityModule : Module<CompressorEligibilityModule> {
        internal static readonly ModuleListOption ExtraList = new ModuleListOption(
            "extraList", "Extra compressible params",
            "Semicolon-separated wildcard patterns of synced parameters to add to the " +
            "compressor's eligible set. List params you know change rarely.");

        private static readonly ModuleListOption[] AllListOptions = { ExtraList };

        internal override string Id => "compressorEligibility";
        internal override string DisplayName => "Compressor: extra eligible params (opt-in list)";
        internal override ModuleKind Kind => ModuleKind.Quality;
        internal override string SettingsGroup => "Parameter compressor (sync bits)";
        internal override string Description =>
            "Adds listed synced parameters to the compressor's eligible set (params stock " +
            "won't compress because no menu control drives them). Inert until the list below " +
            "is filled. Menu-button params and Add-driven params are excluded automatically.";

        internal override IReadOnlyList<ModuleListOption> ListOptions => AllListOptions;

        internal override string ReportStats() => CompressorScope.EligibilityStats;
        internal override void ResetStats() => CompressorScope.ResetStats();

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) {
            return CompressorScope.ReportedEligibilityAdded > 0
                ? ($"+{CompressorScope.ReportedEligibilityAdded} params compressed last bake",
                    CompressorScope.EligibilityStats)
                : ((string, string)?)null;
        }

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            CompressorScope.EnsureInstalled(harmony);
            var solve = ReflectionUtils.Demand(CompressorCompat.SolverPrivateSolve,
                "ParameterCompressorSolverService.GetParamsToOptimize(4 or 5 args)");
            ReflectionUtils.Demand(CompressorCompat.SolverGetParamsUsedInMenu,
                "ParameterCompressorSolverService.GetParamsUsedInMenu(types)");
            ReflectionUtils.Demand(CompressorCompat.DecisionOptimize, "OptimizationDecision.Optimize(int)");
            // The solve must take detached parameter entries, not the parameters asset.
            if (solve.GetParameters()[0].ParameterType != typeof(IEnumerable<VRCExpressionParameters.Parameter>)) {
                throw new MissingMemberException(
                    "ParameterCompressorSolverService.GetParamsToOptimize(IEnumerable<Parameter>, ...)");
            }
            // Releases with the legacy layer take a fifth useBadPriorityMethod flag.
            harmony.Patch(solve, postfix: new HarmonyMethod(typeof(CompressorEligibilityModule),
                solve.GetParameters().Length == 5 ? nameof(LegacySolvePostfix) : nameof(SolvePostfix)));
        }

        private static void LegacySolvePostfix(
            object __instance, object __result, object __0, object __2, int __3, bool __4
        ) {
            if (__4) return;
            SolvePostfix(__instance, __result, __0, __2, __3);
        }

        /** __0: paramz (IEnumerable of Parameter), __2: addDriven (ISet of string), __3: originalCost. */
        private static void SolvePostfix(object __instance, object __result, object __0, object __2, int __3) {
            if (!CompressorScope.RunActive || !CompressorScope.EligibilityActive) return;
            try {
                var compress = (IList<VRCExpressionParameters.Parameter>)
                    CompressorCompat.DecisionCompress.GetValue(__result);
                var present = new HashSet<string>(compress
                    .Where(parameter => parameter != null)
                    .Select(parameter => parameter.name));
                var addDriven = (ISet<string>)__2;
                var buttonTypes = new HashSet<VRCExpressionsMenu.Control.ControlType> {
                    VRCExpressionsMenu.Control.ControlType.Button,
                    VRCExpressionsMenu.Control.ControlType.SubMenu
                };
                var buttonParams = (ISet<string>)ReflectionUtils.InvokeUnwrapped(
                    CompressorCompat.SolverGetParamsUsedInMenu, __instance, new object[] { buttonTypes });

                var additions = ((IEnumerable<VRCExpressionParameters.Parameter>)__0)
                    .Where(parameter => parameter != null
                                        && parameter.networkSynced
                                        && !string.IsNullOrEmpty(parameter.name)
                                        && !present.Contains(parameter.name)
                                        && !buttonParams.Contains(parameter.name)
                                        && !addDriven.Contains(parameter.name)
                                        // Stock fails the build on a non-standard width or signedness.
                                        && CompressorCompat.CanCompressEncoding(parameter)
                                        && CompressorScope.EligibilityGlobs.Any(glob => glob.IsMatch(parameter.name)))
                    .ToList();
                if (additions.Count == 0) return;

                CompressorCompat.DecisionCompress.SetValue(__result, compress.Concat(additions).ToList());
                CompressorCompat.DecisionOptimize.Invoke(__result, new object[] { __3 });
                CompressorScope.LastEligibilityAdded = additions.Count;
            } catch (Exception e) {
                Log.Warn("Compressor eligibility widening fell back to VRCFury: " + e.Message);
            }
        }
    }
}
