using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEditor;

namespace FuryPlusPlus {
    internal static class ProfilePatches {
        private sealed class Aggregate {
            internal long Count;
            internal long InclusiveTicks;
            internal long SelfTicks;
            internal long MaxTicks;
        }

        private sealed class Frame {
            internal string Key;
            internal MethodBase Method;
            internal long Started;
            internal long ChildTicks;
        }

        private static readonly Dictionary<string, Aggregate> Actions = new Dictionary<string, Aggregate>();
        private static readonly Dictionary<string, Aggregate> Methods = new Dictionary<string, Aggregate>();

        [ThreadStatic] private static Stack<Frame> actionFrames;
        [ThreadStatic] private static Stack<Frame> methodFrames;
        [ThreadStatic] private static bool detailed;

        private static Harmony harmonyInstance;
        private static bool detailedTargetsInstalled;
        private static bool active;
        private static long runStarted;
        private static bool stockRun;
        private static string runAvatar;
        // The report waits for the end of the preprocess chain: the parameter passes and VRCFury's
        // compressor run after the main build and only then have their stats.
        private static bool reportPending;
        private static long pendingElapsed;
        private static Exception pendingException;

        internal static void Install(Harmony harmony, VrcfuryCompat targets) {
            harmonyInstance = harmony;
            detailedTargetsInstalled = false;

            harmony.Patch(
                targets.RunMain,
                prefix: new HarmonyMethod(typeof(ProfilePatches), nameof(RunPrefix)),
                finalizer: new HarmonyMethod(typeof(ProfilePatches), nameof(RunFinalizer))
            );
            harmony.Patch(
                targets.ActionCall,
                prefix: new HarmonyMethod(typeof(ProfilePatches), nameof(ActionPrefix)),
                finalizer: new HarmonyMethod(typeof(ProfilePatches), nameof(ActionFinalizer))
            );

            // Per-method trampolines on VRCFury's hottest internals stay until the next script
            // reload, so they are only installed while detailed profiling is on.
            if (Settings.DetailedProfiling) EnsureDetailedTargetsInstalled();
        }

        internal static void EnsureDetailedTargetsInstalled() {
            if (detailedTargetsInstalled || harmonyInstance == null) return;
            detailedTargetsInstalled = true;
            PatchUtils.PatchAllBestEffort(
                harmonyInstance,
                DetailedTargets,
                new HarmonyMethod(typeof(ProfilePatches), nameof(MethodPrefix)),
                new HarmonyMethod(typeof(ProfilePatches), nameof(MethodFinalizer)),
                "Could not profile");
        }

        /** Targets missing from the installed VRCFury are skipped. */
        private static readonly (string TypeName, string[] MethodNames)[] DetailedTargets = {
            ("VF.Service.ArmatureLinkService", new[] {
                "Apply", "ApplyOne", "RewriteSkins", "GetUsageReasons", "GetRootName", "GetLinks"
            }),
            ("VF.Service.ObjectMoveService", new[] { "Move", "ApplyDeferred" }),
            ("VF.Service.FindAnimatedTransformsService", new[] { "Find" }),
            ("VF.Service.AllClipsService", new[] { "RewriteAllClips" }),
            ("VF.Utils.PhysboneUtils", new[] { "RemoveFromPhysbones" }),
            ("VF.Utils.VFGameObject", new[] { "GetConstraints", "Destroy" }),
            ("VF.Service.LayerToTreeService", new[] { "Apply", "OptimizeLayer", "GetBindingsAnimatedInLayer" }),
            ("VF.Service.SaveAssetsService", new[] { "Run" }),
            ("VF.Utils.SaveAssetsSession", new[] {
                "SaveUnsavedComponentAssets", "GetUnsavedChildren", "SaveAssetAndChildren", "RecordWorkLog",
                "FlushWorkLogManifest", "WriteWorkLogManifest"
            }),
            ("VF.Utils.VRCFuryAssetDatabase", new[] {
                "SaveAsset", "AttachAsset", "CreateFolder", "GetUniquePath", "WithoutAssetEditing"
            }),
            ("VF.Utils.MutableManager", new[] {
                "ForEachChild", "ForEachChildObjectReference", "RewriteInternals"
            }),
            ("VF.Inspector.VRCFuryHapticSocketEditor", new[] { "Bake" }),
            ("VF.Builder.Haptics.SpsUpgrader", new[] { "Apply" }),
            ("VF.Service.HapticContactsService", new[] { "AddReceiver" }),
            ("VF.Service.HapticAnimContactsService", new[] { "CreateAnims" }),
            ("VF.Builder.Haptics.PlugSizeDetector", new[] { "GetAutoWorldSize" }),
            ("VF.Builder.MeshBaker", new[] { "BakeMesh" }),
            ("VF.Inspector.VRCFuryHapticPlugEditor", new[] { "GetRenderers" }),
            ("VF.Builder.Haptics.TpsConfigurer", new[] { "HasDpsOrTpsMaterial" }),
            ("VF.Builder.Haptics.SpsPlugUpgrader", new[] { "Discover" }),
            ("VF.Builder.Haptics.TpsUtils", new[] { "HasDpsOrTpsMaterial" }),
            ("VF.Builder.Haptics.PlugRendererFinder", new[] { "GetAutoRenderer", "GetRenderers" }),
            ("VF.Builder.Haptics.PlugMaskGenerator", new[] { "GetMask" })
        };

        private static void RunPrefix(object __0) {
            // A new VRCFury build: an earlier avatar's chain is over. Its stats are already reset,
            // so its report is logged as it stood at the end of its main build.
            FlushPendingReport(rebuild: false);
            BakeHistory.EndStockTail();
            var module = ProfilingModule.Instance;
            if (module == null || !module.Enabled) {
                active = false;
                return;
            }
            Actions.Clear();
            Methods.Clear();
            actionFrames = new Stack<Frame>();
            detailed = Settings.DetailedProfiling;
            methodFrames = detailed ? new Stack<Frame>() : null;
            stockRun = BakeHistory.BenchmarkPending;
            try {
                // RunMain's single argument is the avatar (VFGameObject; ToString = scene path).
                runAvatar = __0?.ToString() ?? "";
            } catch {
                runAvatar = "";
            }
            runStarted = Stopwatch.GetTimestamp();
            active = true;
        }

        private static Exception RunFinalizer(Exception __exception) {
            if (!active) return __exception;

            var elapsed = Stopwatch.GetTimestamp() - runStarted;
            active = false;
            // One-shot: the benchmark flag survives exactly one measured bake, pass or fail. The
            // passes after VRCFury's main build still belong to this bake and stay stock.
            if (stockRun) {
                BakeHistory.BenchmarkPending = false;
                BakeHistory.BeginStockTail();
            }
            if (__exception == null) {
                try {
                    BakeHistory.RecordBake(
                        ToMilliseconds(elapsed), runAvatar, MeaningfulPhases(), stockRun);
                } catch {
                    // History is cosmetic; recording must never break a bake.
                }
            }
            pendingElapsed = elapsed;
            pendingException = __exception;
            FuryPlusPlusProfilerApi.SetLastReport(BuildReport(elapsed, __exception));
            if (!reportPending) {
                reportPending = true;
                // BakeChainEndPass logs it at the end of the chain; this covers a chain that stops early.
                EditorApplication.delayCall += () => FlushPendingReport(rebuild: true);
            }
            return __exception;
        }

        /** Logs the pending report, first rebuilt with the stats of the passes after the main build. */
        internal static void FlushPendingReport(bool rebuild) {
            if (!reportPending) return;
            reportPending = false;
            if (rebuild) {
                try {
                    FuryPlusPlusProfilerApi.SetLastReport(BuildReport(pendingElapsed, pendingException));
                } catch {
                    // Keep the report built at the end of VRCFury's main build.
                }
            }
            UnityEngine.Debug.Log(FuryPlusPlusProfilerApi.LastReport);
        }

        /**
         * Every phase down to 1 ms, capped at 128. Keep the floor near zero: a phase Fury++
         * speeds up below it would vanish from the record and read as "skipped".
         */
        private static List<(string Name, double Ms)> MeaningfulPhases() {
            const double floor = 1.0;
            return Actions
                .OrderByDescending(pair => pair.Value.InclusiveTicks)
                .Select(pair => (pair.Key, ToMilliseconds(pair.Value.InclusiveTicks)))
                .Where(pair => pair.Item2 >= floor)
                .Take(128)
                .ToList();
        }

        private static void ActionPrefix(object __instance) {
            if (!active) return;

            string key;
            try {
                var targets = Bootstrap.Compat;
                var service = targets.ActionGetService.Invoke(__instance, null);
                var methodName = targets.ActionGetName.Invoke(__instance, null) as string ?? "?";
                key = (service?.GetType().Name ?? "?") + "." + methodName;
            } catch {
                key = "UnknownAction";
            }

            actionFrames.Push(new Frame { Key = key, Started = Stopwatch.GetTimestamp() });
        }

        private static Exception ActionFinalizer(Exception __exception) {
            if (!active || actionFrames == null || actionFrames.Count == 0) return __exception;

            var frame = actionFrames.Pop();
            var elapsed = Stopwatch.GetTimestamp() - frame.Started;
            Add(Actions, frame.Key, elapsed, elapsed);
            return __exception;
        }

        private static readonly Dictionary<MethodBase, string> MethodKeys =
            new Dictionary<MethodBase, string>();
        // Composed "action > method" keys are cached because the detailed targets are hot.
        private static readonly Dictionary<(string, MethodBase), string> ComposedKeys =
            new Dictionary<(string, MethodBase), string>();

        private static string BuildKey(MethodBase method) {
            if (!MethodKeys.TryGetValue(method, out var key)) {
                key = method.DeclaringType?.Name + "." + method.Name;
                MethodKeys[method] = key;
            }
            if (actionFrames == null || actionFrames.Count == 0) return key;

            var actionKey = actionFrames.Peek().Key;
            if (!ComposedKeys.TryGetValue((actionKey, method), out var composed)) {
                composed = actionKey + " > " + key;
                ComposedKeys[(actionKey, method)] = composed;
            }
            return composed;
        }

        private static void MethodPrefix(MethodBase __originalMethod) {
            if (!active || !detailed) return;

            methodFrames.Push(new Frame {
                Key = BuildKey(__originalMethod),
                Method = __originalMethod,
                Started = Stopwatch.GetTimestamp()
            });
        }

        private static Exception MethodFinalizer(MethodBase __originalMethod, Exception __exception) {
            if (!active || !detailed || methodFrames == null || methodFrames.Count == 0) {
                return __exception;
            }

            var frame = methodFrames.Pop();
            if (!ReferenceEquals(frame.Method, __originalMethod)) {
                methodFrames.Clear();
                return __exception;
            }
            var elapsed = Stopwatch.GetTimestamp() - frame.Started;
            var self = Math.Max(0, elapsed - frame.ChildTicks);
            Add(Methods, frame.Key, elapsed, self);

            if (methodFrames.Count > 0) {
                methodFrames.Peek().ChildTicks += elapsed;
            }
            return __exception;
        }

        private static void Add(Dictionary<string, Aggregate> output, string key, long inclusive, long self) {
            if (!output.TryGetValue(key, out var aggregate)) {
                aggregate = new Aggregate();
                output[key] = aggregate;
            }
            aggregate.Count++;
            aggregate.InclusiveTicks += inclusive;
            aggregate.SelfTicks += self;
            aggregate.MaxTicks = Math.Max(aggregate.MaxTicks, inclusive);
        }

        private static string BuildReport(long elapsedTicks, Exception exception) {
            var builder = new StringBuilder();
            builder.AppendLine(
                $"[FuryPlusPlus] VRCFury profile: {ToMilliseconds(elapsedTicks):F3} ms total" +
                (stockRun ? " (stock benchmark — FuryPlusPlus modules disabled)" : "") +
                (exception == null ? "" : $" (failed: {exception.GetType().Name})")
            );
            if (exception != null) {
                builder.AppendLine("Failure: " + FormatException(exception));
            }
            builder.AppendLine("Top actions (exact call duration):");
            AppendAggregates(builder, Actions, 40);

            if (detailed) {
                builder.AppendLine("Detailed internals (inclusive / self / calls / max):");
                AppendAggregates(builder, Methods, 80);
            }

            // Only modules that ran in this bake: an off module's stats belong to an earlier one.
            foreach (var module in ModuleRegistry.All) {
                if (!ModuleRegistry.IsOn(module)) continue;
                string stats = null;
                try {
                    stats = module.ReportStats();
                } catch {
                    // A stats formatter must never break the report.
                }
                if (stats != null) builder.AppendLine($"  {module.Id}: {stats}");
            }
            builder.AppendLine("Modules: " + ModuleRegistry.DescribeStates());
            return builder.ToString();
        }

        private static string FormatException(Exception exception) {
            var parts = new List<string>();
            for (var current = exception; current != null && parts.Count < 6; current = current.InnerException) {
                parts.Add(current.GetType().Name + ": " + current.Message.Replace('\r', ' ').Replace('\n', ' '));
            }
            return string.Join(" -> ", parts);
        }

        private static void AppendAggregates(
            StringBuilder builder,
            Dictionary<string, Aggregate> values,
            int limit
        ) {
            foreach (var pair in values.OrderByDescending(pair => pair.Value.InclusiveTicks).Take(limit)) {
                var value = pair.Value;
                builder.AppendLine(
                    $"{ToMilliseconds(value.InclusiveTicks),12:F3} / " +
                    $"{ToMilliseconds(value.SelfTicks),12:F3} / " +
                    $"{value.Count,7} / {ToMilliseconds(value.MaxTicks),12:F3} ms  {pair.Key}"
                );
            }
        }

        internal static double ToMilliseconds(long ticks) {
            return ticks * 1000.0 / Stopwatch.Frequency;
        }
    }

    /**
     * The last callback of the preprocess chain, after VRCFury's parameter compressor
     * (int.MaxValue - 100): the bake report gains the stats of everything that ran after
     * VRCFury's main build and is logged, and a benchmark's stock tail ends.
     */
    internal sealed class BakeChainEndPass : GuardedPreprocessorPass {
        public override int callbackOrder => int.MaxValue;

        protected override bool Run(UnityEngine.GameObject avatarObject) {
            ProfilePatches.FlushPendingReport(rebuild: true);
            BakeHistory.EndStockTail();
            return true;
        }
    }

    /** Public API: scripts read the last bake report here. */
    public static class FuryPlusPlusProfilerApi {
        public static string LastReport { get; private set; }

        internal static void SetLastReport(string report) {
            LastReport = report ?? "";
            SessionState.SetString("FuryPlusPlus.LastProfile", LastReport);
        }

        /** Prints the last report, or the copy saved in this Editor session. */
        public static void LogLastReport() {
            var report = LastReport;
            if (string.IsNullOrEmpty(report)) {
                report = SessionState.GetString("FuryPlusPlus.LastProfile", "");
            }
            if (string.IsNullOrEmpty(report)) {
                Log.Info("No profile report captured yet — run a VRCFury bake first.");
            } else {
                UnityEngine.Debug.Log(report);
            }
        }
    }
}
