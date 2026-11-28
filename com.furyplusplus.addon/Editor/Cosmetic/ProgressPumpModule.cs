using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using UnityEditor;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * A synchronous bake blocks the editor loop, so the progress window only repaints at
     * VRCFury's own Progress() calls. This calls EditorWindow.RepaintImmediately (as VRCFury's
     * RepaintNow does) from throttled prefixes inside long phases, at most 20 times a second.
     * A missing pump target only means one pump site fewer.
     */
    internal sealed class ProgressPumpModule : Module<ProgressPumpModule> {

        internal override string Id => "progressPump";
        internal override string DisplayName => "Keep the progress bar moving";
        internal override ModuleKind Kind => ModuleKind.Cosmetic;
        internal override string SettingsGroup => "Editor visuals";
        internal override string Description =>
            "Repaints VRCFury's progress window during its long phases so the bar keeps moving.";
        internal override string Details =>
            "At most 20 repaints a second.";

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            ProgressPumpPatch.Install(harmony, compat);
        }

        internal override string ReportStats() {
            var pumps = ProgressPumpPatch.RepaintsThisWindow;
            return pumps > 0 ? $"midPhaseRepaints={pumps}" : null;
        }

        // Without a themed window the pump never registers, so the count would outlive its bake.
        internal override void ResetStats() => ProgressPumpPatch.RepaintsThisWindow = 0;
    }

    internal static class ProgressPumpPatch {
        internal static int RepaintsThisWindow;

        private static long minIntervalTicks;
        private static long lastPumpTimestamp;
        private static int mainThreadId;
        private static bool pumping;
        private static WeakReference<EditorWindow> target;
        private static Action beforeRepaint;
        private static MethodInfo repaintImmediately;

        /** Moderately hot methods spread across the long phases. */
        private static readonly (string TypeName, string[] MethodNames)[] PumpTargets = {
            ("VF.Service.LayerToTreeService", new[] { "OptimizeLayer", "GetBindingsAnimatedInLayer" }),
            ("VF.Service.ObjectMoveService", new[] { "Move" }),
            ("VF.Service.ArmatureLinkService", new[] { "ApplyOne" }),
            ("VF.Service.FindAnimatedTransformsService", new[] { "Find" }),
            ("VF.Utils.MutableManager", new[] { "RewriteInternals" }),
            ("VF.Utils.VRCFuryAssetDatabase", new[] { "SaveAsset", "AttachAsset" }),
            ("VF.Utils.SaveAssetsSession", new[] { "SaveAssetAndChildren" }),
            ("VF.Inspector.VRCFuryHapticSocketEditor", new[] { "Bake" }),
            ("VF.Builder.MeshBaker", new[] { "BakeMesh" }),
        };

        internal static void Install(Harmony harmony, VrcfuryCompat compat) {
            ProgressWindowCompat.EnsureResolved();
            repaintImmediately = ReflectionUtils.Demand(
                ProgressWindowCompat.RepaintImmediately,
                "EditorWindow.RepaintImmediately()");
            minIntervalTicks = Stopwatch.Frequency / 20;
            mainThreadId = Thread.CurrentThread.ManagedThreadId;

            var pump = new HarmonyMethod(typeof(ProgressPumpPatch), nameof(PumpPrefix));
            harmony.Patch(compat.ActionCall, prefix: pump);
            PatchUtils.PatchAllBestEffort(harmony, PumpTargets, pump, null, "Progress pump skipped");
        }

        /**
         * Called when the theme takes over a progress window: the phase boundary where Enabled is
         * read. `update` runs before each pumped repaint, to advance live times and animations.
         */
        internal static void RegisterWindow(EditorWindow window, Action update) {
            if (!ModuleRegistry.IsOn(ProgressPumpModule.Instance)) return;
            RepaintsThisWindow = 0;
            lastPumpTimestamp = 0;
            target = new WeakReference<EditorWindow>(window);
            beforeRepaint = update;
        }

        private static void PumpPrefix() {
            var reference = target;
            if (reference == null || pumping) return;
            if (Thread.CurrentThread.ManagedThreadId != mainThreadId) return;
            var now = Stopwatch.GetTimestamp();
            if (now - lastPumpTimestamp < minIntervalTicks) return;
            lastPumpTimestamp = now;
            // VRCFury clears the active RenderTexture before RunMain because
            // RepaintImmediately can segfault with one live; mid-phase bakes can set one.
            if (RenderTexture.active != null) return;
            try {
                pumping = true;
                if (!reference.TryGetTarget(out var window) || window == null) {
                    target = null; // window closed/destroyed — bake over
                    beforeRepaint = null;
                    return;
                }
                beforeRepaint?.Invoke();
                repaintImmediately.Invoke(window, null);
                RepaintsThisWindow++;
            } catch {
                target = null; // one repaint failure ends pumping for this bake
            } finally {
                pumping = false;
            }
        }
    }
}
