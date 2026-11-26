using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEditor;
using VRC.SDK3.Avatars.ScriptableObjects;
using ControlType = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control.ControlType;

namespace FuryPlusPlus {
    /**
     * Replaces the compressor's greedy solver with an exhaustive search over every (option set
     * × numberSlots × boolSlots) under the bit limit, minimizing batches per sync (ties: fewer
     * compressed params, less aggressive set, lower cost, fewer slots). Desktop only: mobile
     * replays the desktop decision. Batch counts come through the patched GetBatches, so the
     * search optimizes the lane-packed / sub-8 geometry directly.
     *
     * Known delta: stock's advisory "you could unsync these" warnings are not reproduced.
     */
    internal sealed class CompressorSolverModule : Module<CompressorSolverModule> {
        internal override string Id => "compressorSolver";
        internal override string DisplayName => "Find the fewest sync batches";
        internal override ModuleKind Kind => ModuleKind.Quality;
        internal override string SettingsGroup => "Parameter compressor (sync bits)";
        internal override string Description =>
            "Tries every compressor layout instead of VRCFury's greedy pick, for the fewest " +
            "batches per sync (less sync delay) within the bit limit.";
        internal override string Details =>
            "Runs on PC builds only; Android/Quest builds reuse the result through VRCFury's own " +
            "alignment file.";

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            CompressorScope.EnsureInstalled(harmony);
            CompressorSolverPatch.Resolve();
            harmony.Patch(
                CompressorCompat.SolverPublicSolve,
                prefix: new HarmonyMethod(typeof(CompressorSolverPatch), nameof(CompressorSolverPatch.Prefix))
            );
        }

        internal override string ReportStats() => CompressorScope.SolverStats;
        internal override void ResetStats() => CompressorScope.ResetStats();

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) {
            return CompressorScope.ReportedSolverBatches > 0
                ? ($"{Count(CompressorScope.ReportedSolverBatches, "batch", "batches")} per sync last bake", CompressorScope.SolverStats)
                : ((string, string)?)null;
        }
    }

    internal static class CompressorSolverPatch {
        internal static void Resolve() {
            CompressorCompat.DemandCore();
            ReflectionUtils.Demand(CompressorCompat.SolverPublicSolve,
                "ParameterCompressorSolverService.GetParamsToOptimize()");
            var privateSolve = ReflectionUtils.Demand(CompressorCompat.SolverPrivateSolve,
                "ParameterCompressorSolverService.GetParamsToOptimize(4 or 5 args)");
            ReflectionUtils.Demand(CompressorCompat.SolverExpressionParams,
                "ParameterCompressorSolverService.expressionParams");
            ReflectionUtils.Demand(CompressorCompat.SolverControllers, "ParameterCompressorSolverService.controllers");
            ReflectionUtils.Demand(CompressorCompat.ExpressionParamsSnapshot, "ExpressionParamsService.GetSnapshot()");
            ReflectionUtils.Demand(CompressorCompat.ExpressionParamsTotalCost, "ExpressionParamsService.CalcTotalCost()");
            ReflectionUtils.Demand(CompressorCompat.GetMaxCost, "ExpressionParamsService.GetMaxCost()");
            var paramzType = privateSolve.GetParameters()[0].ParameterType;
            if (!paramzType.IsAssignableFrom(typeof(VRCExpressionParameters.Parameter[]))) {
                throw new MissingMemberException(
                    "ParameterCompressorSolverService.GetParamsToOptimize(IEnumerable<Parameter>, ...)");
            }
            ReflectionUtils.Demand(CompressorCompat.ControllersGetAll, "ControllersService.GetAllUsedControllers()");
            ReflectionUtils.Demand(CompressorCompat.SolverOutputType,
                "VF.Service.Compressor.ParameterCompressorSolverOutput");
            ReflectionUtils.Demand(CompressorCompat.OutputDecision, "ParameterCompressorSolverOutput.decision");
            ReflectionUtils.Demand(CompressorCompat.OutputOptions, "ParameterCompressorSolverOutput.options");
            ReflectionUtils.Demand(CompressorCompat.SelectionOptionsType, "ParamSelectionOptions");
            ReflectionUtils.Demand(CompressorCompat.OptionsAllowedMenuTypes, "ParamSelectionOptions.allowedMenuTypes");
            ReflectionUtils.Demand(CompressorCompat.CompressorMenuItemGet, "CompressorMenuItem.Get()");
            UploadCompat.DemandCore();
            ReflectionUtils.Demand(CompressorCompat.ControllerLayers, "VFController.layers");
            ReflectionUtils.Demand(CompressorCompat.LayerGetDrivers, "VFLayer.GetBehaviours<VRCAvatarParameterDriver>()");
        }

        internal static bool Prefix(object __instance, ref object __result) {
            if (!CompressorScope.RunActive || !CompressorScope.SolverActive) return true;
            var target = EditorUserBuildSettings.activeBuildTarget;
            if (target == BuildTarget.Android || target == BuildTarget.iOS) return true;
            try {
                var solved = Solve(__instance);
                if (solved == null) return true;
                __result = solved;
                return false;
            } catch (Exception e) when (!(e is CompressionDeclined)) {
                Log.Warn("Compressor solver fell back to VRCFury: " + e.Message);
                return true;
            }
        }

        /** The user chose "Fail the Build"; this one must reach VRCFury instead of falling back. */
        private sealed class CompressionDeclined : Exception {
            internal CompressionDeclined(string message) : base(message) { }
        }

        // The seven option sets stock tries, least aggressive first.
        private static readonly ControlType[][] OptionSets = {
            new[] { ControlType.RadialPuppet },
            new[] { ControlType.Toggle },
            new[] { ControlType.RadialPuppet, ControlType.Toggle },
            new[] { ControlType.TwoAxisPuppet, ControlType.FourAxisPuppet },
            new[] { ControlType.RadialPuppet, ControlType.TwoAxisPuppet, ControlType.FourAxisPuppet },
            new[] { ControlType.Toggle, ControlType.TwoAxisPuppet, ControlType.FourAxisPuppet },
            new[] { ControlType.RadialPuppet, ControlType.Toggle, ControlType.TwoAxisPuppet, ControlType.FourAxisPuppet },
        };

        /** Returns the solver output, or null to fall back to the stock solver. */
        private static object Solve(object solver) {
            // Stock's inputs: detached entry copies, the live asset's cost, and the SDK limit.
            var expressionParams = CompressorCompat.SolverExpressionParams.GetValue(solver);
            var paramz = (VRCExpressionParameters.Parameter[])ReflectionUtils.InvokeUnwrapped(
                CompressorCompat.ExpressionParamsSnapshot, expressionParams, null);
            var originalCost = (int)ReflectionUtils.InvokeUnwrapped(
                CompressorCompat.ExpressionParamsTotalCost, expressionParams, null);
            var maxCost = (int)CompressorCompat.GetMaxCost.Invoke(null, null);
            if (originalCost <= maxCost) return CompressorCompat.NewSolverOutput();

            var addDriven = CollectAddDrivenParams(solver);

            // Lexicographic ranking key, lower is better.
            var best = (Batches: int.MaxValue, Compressed: int.MaxValue, Set: int.MaxValue,
                Cost: int.MaxValue, Slots: int.MaxValue);
            object bestDecision = null;
            var bestNumberSlots = 0;
            var bestBoolSlots = 0;
            var evaluated = 0;

            for (var setIndex = 0; setIndex < OptionSets.Length; setIndex++) {
                var allowed = new HashSet<ControlType>(OptionSets[setIndex]);
                var decision = ReflectionUtils.InvokeUnwrapped(CompressorCompat.SolverPrivateSolve, solver,
                    CompressorCompat.PrivateSolveArgs(paramz, allowed, addDriven, originalCost));
                var compress = (IList<VRCExpressionParameters.Parameter>)
                    CompressorCompat.DecisionCompress.GetValue(decision);
                if (compress.Count == 0) continue;

                var boolCount = compress.Count(p => p.valueType == VRCExpressionParameters.ValueType.Bool);
                var numberCount = compress.Count - boolCount;
                var minNumberSlots = numberCount > 0 ? 1 : 0;
                var maxNumberSlots = Math.Min(numberCount, 32);
                var minBoolSlots = boolCount > 0 ? 1 : 0;
                var maxBoolSlots = Math.Min(boolCount, 255);

                for (var numberSlots = minNumberSlots; numberSlots <= maxNumberSlots; numberSlots++) {
                    for (var boolSlots = minBoolSlots; boolSlots <= maxBoolSlots; boolSlots++) {
                        CompressorCompat.DecisionNumberSlots.SetValue(decision, numberSlots);
                        CompressorCompat.DecisionBoolSlots.SetValue(decision, boolSlots);
                        var cost = (int)CompressorCompat.DecisionGetFinalCost
                            .Invoke(decision, new object[] { originalCost });
                        if (cost > maxCost) continue;
                        var batches = (int)CompressorCompat.DecisionGetBatchCount.Invoke(decision, null);
                        evaluated++;

                        var key = (batches, compress.Count, setIndex, cost, numberSlots + boolSlots);
                        if (key.CompareTo(best) >= 0) continue;
                        best = key;
                        bestNumberSlots = numberSlots;
                        bestBoolSlots = boolSlots;
                        bestDecision = decision;
                    }
                }
            }

            if (bestDecision == null) return null;

            // The grid left the last-tried slot values on the decision; restore the winners.
            CompressorCompat.DecisionNumberSlots.SetValue(bestDecision, bestNumberSlots);
            CompressorCompat.DecisionBoolSlots.SetValue(bestDecision, bestBoolSlots);

            var setting = CompressorCompat.CompressorMenuItemGet.Invoke(null, null)?.ToString();
            if (setting == "Fail") return null;
            if (setting == "Ask") {
                var msg = $"Your avatar is out of space for parameters! Your avatar uses {originalCost}/{maxCost} bits." +
                          " VRCFury can compress your parameters to fit, at the expense of slightly slower toggle" +
                          " syncing in game. Is this okay?\n\n(Solved by FuryPlusPlus: " +
                          $"{best.Batches} batches per sync, {best.Cost}/{maxCost} bits.)";
                if (!EditorUtility.DisplayDialog("Out of parameter space", msg,
                        "Ok (Accept Compression)", "Fail the Build")) {
                    // As stock after "Fail the Build": fail an upload, compress nothing otherwise.
                    // Handing back to the stock solver would ask the same question again.
                    if (UploadCompat.IsActuallyUploading(assumeOnFailure: true)) {
                        throw new CompressionDeclined($"Your avatar is out of space for parameters! Your avatar uses "
                            + $"{originalCost}/{maxCost} bits. Ask your avatar creator, or the creator of the last "
                            + "prop you've added, if there are any parameters you can remove to make space.");
                    }
                    return CompressorCompat.NewSolverOutput();
                }
            }

            var output = CompressorCompat.NewSolverOutput();
            CompressorCompat.OutputDecision.SetValue(output, bestDecision);
            var options = CompressorCompat.NewSelectionOptions();
            CompressorCompat.OptionsAllowedMenuTypes.SetValue(options, new List<ControlType>(OptionSets[best.Set]));
            CompressorCompat.OutputOptions.SetValue(output, options);

            CompressorScope.LastSolverBatches = best.Batches;
            CompressorScope.LastSolverImprovement =
                $"{best.Batches} batches per sync at {best.Cost}/{maxCost} bits " +
                $"({best.Compressed} params compressed, {evaluated} combinations searched)";
            return output;
        }

        private static ISet<string> CollectAddDrivenParams(object solver) {
            var addDriven = new HashSet<string>();
            var controllers = CompressorCompat.SolverControllers.GetValue(solver);
            foreach (var controller in (IEnumerable)CompressorCompat.ControllersGetAll.Invoke(controllers, null)) {
                foreach (var layer in (IEnumerable)CompressorCompat.ControllerLayers.GetValue(controller)) {
                    foreach (var behaviour in (IEnumerable)CompressorCompat.LayerGetDrivers.Invoke(layer, null)) {
                        if (!(behaviour is VRC.SDK3.Avatars.Components.VRCAvatarParameterDriver driver)) continue;
                        foreach (var parameter in driver.parameters) {
                            if (parameter.type == VRC.SDKBase.VRC_AvatarParameterDriver.ChangeType.Add) {
                                addDriven.Add(parameter.name);
                            }
                        }
                    }
                }
            }
            return addDriven;
        }
    }
}
