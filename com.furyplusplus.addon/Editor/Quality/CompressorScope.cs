using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace FuryPlusPlus {
    /**
     * Shared runtime for the compressor modules. A prefix/finalizer pair on
     * ParameterCompressorService.Apply latches each module's switch and list for the run;
     * a postfix on OptimizationDecision.GetBatches rewrites the batch geometry:
     *  1. sub-8-bit pairs: each pair's partner rides its representative's int lane, so it
     *     leaves the number stream;
     *  2. lane packing: trailing bools move into the idle int slots of the trailing batches,
     *     shrinking the batch count (and with it sync time and the index bit count).
     *
     * Both are pure functions of (compress order, numberSlots, boolSlots, configured lists),
     * the tuple VRCFury's mobile alignment replays, so desktop and mobile derive the same
     * layout; FppSidecar fails mobile builds whose inputs differ. Every batch-geometry
     * consumer (cost, batch count, BuildLayer) goes through GetBatches, so costs stay consistent.
     */
    internal static class CompressorScope {
        private static bool installed;

        internal static bool RunActive;
        internal static bool LanePackingActive;
        internal static bool Sub8Active;
        internal static bool SolverActive;
        internal static bool EligibilityActive;
        internal static List<Regex> Sub8Globs = new List<Regex>();
        internal static List<Regex> EligibilityGlobs = new List<Regex>();

        // The current Apply run, logged once from the finalizer.
        internal static int LastMovedBools;
        internal static int LastStockBatches;
        internal static int LastPackedBatches;
        internal static int LastSub8Pairs;
        internal static int LastEligibilityAdded;
        internal static string LastSolverImprovement;
        internal static int LastSolverBatches;

        // The last run that changed something, for the profiler report and settings chips.
        internal static string LanePackingStats;
        internal static string Sub8Stats;
        internal static string SolverStats;
        internal static string EligibilityStats;
        internal static int ReportedSub8Pairs;
        internal static int ReportedEligibilityAdded;
        internal static int ReportedStockBatches;
        internal static int ReportedPackedBatches;
        internal static int ReportedSolverBatches;

        private static IList<VRCExpressionParameters.Parameter> lastPairsKey;
        private static List<(VRCExpressionParameters.Parameter, VRCExpressionParameters.Parameter)> lastPairs;

        /** Called when a VRCFury build starts; the Last* fields reset per Apply run already. */
        internal static void ResetStats() {
            LanePackingStats = Sub8Stats = SolverStats = EligibilityStats = null;
            ReportedSub8Pairs = ReportedEligibilityAdded = ReportedStockBatches = ReportedPackedBatches =
                ReportedSolverBatches = 0;
        }

        /** Bootstrap removed every patch (mid-session re-init); require a fresh install. */
        internal static void NotifyUnpatched() {
            installed = false;
        }

        internal static void EnsureInstalled(Harmony harmony) {
            if (installed) return;
            CompressorCompat.DemandCore();
            harmony.Patch(
                CompressorCompat.CompressorApply,
                prefix: new HarmonyMethod(typeof(CompressorScope), nameof(ApplyPrefix)),
                finalizer: new HarmonyMethod(typeof(CompressorScope), nameof(ApplyFinalizer))
            );
            harmony.Patch(
                CompressorCompat.DecisionGetBatches,
                postfix: new HarmonyMethod(typeof(CompressorScope), nameof(BatchesPostfix))
            );
            if (CompressorCompat.LayerBuildLayer != null) {
                harmony.Patch(
                    CompressorCompat.LayerBuildLayer,
                    prefix: new HarmonyMethod(typeof(CompressorScope), nameof(ResetGeometryStats))
                );
            }
            installed = true;
        }

        /**
         * The solver's grid stamps geometry stats thousands of times; the BuildLayer prefix
         * resets them so the logged numbers describe the final geometry.
         */
        private static void ResetGeometryStats() {
            LastMovedBools = 0;
            LastStockBatches = 0;
            LastPackedBatches = 0;
            LastSub8Pairs = 0;
        }

        private static List<Regex> ListGlobs(Module module, ModuleListOption option) {
            return ModuleRegistry.IsOn(module)
                ? Globs.Parse(Settings.GetListOption(module, option))
                : new List<Regex>();
        }

        private static void ApplyPrefix() {
            lastPairsKey = null;
            lastPairs = null;
            LanePackingActive = ModuleRegistry.IsOn(CompressorLanePackingModule.Instance);
            Sub8Globs = ListGlobs(CompressorSub8Module.Instance, CompressorSub8Module.PrecisionList);
            Sub8Active = Sub8Globs.Count > 0;
            SolverActive = ModuleRegistry.IsOn(CompressorSolverModule.Instance);
            EligibilityGlobs = ListGlobs(CompressorEligibilityModule.Instance, CompressorEligibilityModule.ExtraList);
            EligibilityActive = EligibilityGlobs.Count > 0;
            ResetGeometryStats();
            LastEligibilityAdded = 0;
            LastSolverImprovement = null;
            LastSolverBatches = 0;
            RunActive = true;
        }

        private static Exception ApplyFinalizer(Exception __exception) {
            RunActive = false;
            if (LastMovedBools > 0) {
                Log.Info($"Compressor lane packing: moved {LastMovedBools} trailing bool(s) into idle " +
                         $"int lanes ({LastStockBatches} → {LastPackedBatches} batches per sync).");
                LanePackingStats = $"movedBools={LastMovedBools} batches={LastStockBatches}->{LastPackedBatches}";
                ReportedStockBatches = LastStockBatches;
                ReportedPackedBatches = LastPackedBatches;
            }
            if (LastSub8Pairs > 0) {
                Log.Info($"Compressor sub-8-bit lanes: {LastSub8Pairs} float pair(s) share an int lane " +
                         "at 4-bit precision each.");
                Sub8Stats = $"packedPairs={LastSub8Pairs}";
                ReportedSub8Pairs = LastSub8Pairs;
            }
            if (LastEligibilityAdded > 0) {
                Log.Info($"Compressor eligibility: {LastEligibilityAdded} listed parameter(s) added to " +
                         "the compressible set.");
                EligibilityStats = $"extraParams={LastEligibilityAdded}";
                ReportedEligibilityAdded = LastEligibilityAdded;
            }
            if (LastSolverImprovement != null) {
                Log.Info("Compressor solver: " + LastSolverImprovement);
                SolverStats = LastSolverImprovement;
                ReportedSolverBatches = LastSolverBatches;
            }
            return __exception;
        }

        private static void BatchesPostfix(object __instance, object __result) {
            if (!RunActive || (!LanePackingActive && !Sub8Active)) return;
            try {
                if (CompressorCompat.UsesLegacyLayer(__instance)) return;

                var numberBatches =
                    (List<List<VRCExpressionParameters.Parameter>>)CompressorCompat.BatchesItem1.GetValue(__result);
                var boolBatches =
                    (List<List<VRCExpressionParameters.Parameter>>)CompressorCompat.BatchesItem2.GetValue(__result);
                var numberSlots = (int)CompressorCompat.DecisionNumberSlots.GetValue(__instance);
                var boolSlots = (int)CompressorCompat.DecisionBoolSlots.GetValue(__instance);

                var numbers = numberBatches.SelectMany(batch => batch).ToList();
                var bools = boolBatches.SelectMany(batch => batch).ToList();
                var changed = false;

                if (Sub8Active) {
                    var pairs = ComputeSub8Pairs(
                        (IList<VRCExpressionParameters.Parameter>)CompressorCompat.DecisionCompress.GetValue(__instance));
                    if (pairs.Count > 0) {
                        var partners = new HashSet<VRCExpressionParameters.Parameter>(pairs.Select(pair => pair.Partner));
                        changed = numbers.RemoveAll(partners.Contains) > 0;
                        LastSub8Pairs = pairs.Count;
                    }
                }

                if (LanePackingActive && numberSlots > 0 && bools.Count > 0) {
                    var numberBatchCount = (numbers.Count + numberSlots - 1) / numberSlots;
                    var boolBatchCount = boolSlots == 0 ? int.MaxValue : (bools.Count + boolSlots - 1) / boolSlots;
                    if (boolBatchCount > numberBatchCount) {
                        // Smallest batch count whose bool lanes plus idle int slots hold every bool.
                        var target = Math.Max(1, numberBatchCount);
                        while ((long)target * boolSlots + ((long)target * numberSlots - numbers.Count) < bools.Count) {
                            target++;
                        }
                        if (target < boolBatchCount) {
                            var keepInBoolLanes = Math.Min(bools.Count, target * boolSlots);
                            var overflow = bools.Skip(keepInBoolLanes).ToList();
                            bools = bools.Take(keepInBoolLanes).ToList();
                            numbers.AddRange(overflow);
                            LastMovedBools = overflow.Count;
                            LastStockBatches = boolBatchCount;
                            LastPackedBatches = target;
                            changed = true;
                        }
                    }
                }

                if (!changed) return;
                RebuildChunks(numberBatches, numbers, numberSlots);
                RebuildChunks(boolBatches, bools, boolSlots);
            } catch (Exception e) {
                // Geometry rewrites must never break a build: leave stock batches in place.
                LanePackingActive = false;
                Sub8Active = false;
                Log.Warn("Compressor batch packing fell back to VRCFury: " + e.Message);
            }
        }

        private static void RebuildChunks(
            List<List<VRCExpressionParameters.Parameter>> target,
            List<VRCExpressionParameters.Parameter> items,
            int chunkSize
        ) {
            target.Clear();
            if (chunkSize <= 0) return;
            for (var start = 0; start < items.Count; start += chunkSize) {
                target.Add(items.GetRange(start, Math.Min(chunkSize, items.Count - start)));
            }
        }

        /**
         * The listed floats that share int lanes, paired consecutively in compress order (an
         * odd leftover keeps the stock path). Only standard 8-bit signed floats: the 4-bit
         * plateaus span that range. Cached by compress-list reference because the solver's
         * grid calls GetBatches thousands of times on one decision.
         */
        internal static List<(VRCExpressionParameters.Parameter Rep, VRCExpressionParameters.Parameter Partner)>
            ComputeSub8Pairs(IList<VRCExpressionParameters.Parameter> compress) {
            if (ReferenceEquals(compress, lastPairsKey) && lastPairs != null) return lastPairs;
            var result = new List<(VRCExpressionParameters.Parameter, VRCExpressionParameters.Parameter)>();
            lastPairsKey = compress;
            lastPairs = result;
            if (!Sub8Active || Sub8Globs.Count == 0) return result;
            var matching = compress
                .Where(parameter => parameter != null
                                    && parameter.valueType == VRCExpressionParameters.ValueType.Float
                                    && ParameterEncoding.IsStandard(parameter)
                                    && !string.IsNullOrEmpty(parameter.name)
                                    && Sub8Globs.Any(glob => glob.IsMatch(parameter.name)))
                .ToList();
            for (var i = 0; i + 1 < matching.Count; i += 2) {
                result.Add((matching[i], matching[i + 1]));
            }
            return result;
        }
    }
}
