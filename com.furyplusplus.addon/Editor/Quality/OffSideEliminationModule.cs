using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;

namespace FuryPlusPlus {
    /**
     * Upgrades two-sided layer-to-blendtree conversions to the one-sided form. A converted
     * toggle's off clip is written every frame the toggle is off; when it only writes rest
     * values (which the WD defaults layer writes anyway) and no other FX layer of any priority
     * nor any non-FX controller animates those bindings, LayerToTreeService gets null for that
     * side from Make0LengthClipForState and fills it with an empty clip. The bindings then fall
     * back to the same rest values without per-frame writes. At most one side per layer is
     * dropped, so the layer stays convertible. Rest-value rules are NoOpCurveStripPass's.
     */
    internal sealed class OffSideEliminationModule : Module<OffSideEliminationModule> {
        internal override string Id => "offSideElimination";
        internal override string DisplayName => "Make toggles one-sided";
        internal override ModuleKind Kind => ModuleKind.Quality;
        internal override string SettingsGroup => "Animator layers";
        internal override string Description =>
            "Blendtree toggles whose off state only writes resting values switch to the one-sided " +
            "form, so they write nothing per frame while off.";

        internal override void Install(Harmony harmony, VrcfuryCompat compat) =>
            OffSideEliminationPatch.Install(harmony);

        internal override string ReportStats() => OffSideEliminationPatch.LastStats;
        internal override void ResetStats() { OffSideEliminationPatch.LastStats = null; OffSideEliminationPatch.LastUpgraded = 0; }

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) =>
            OffSideEliminationPatch.LastUpgraded > 0
                ? ($"{Count(OffSideEliminationPatch.LastUpgraded, "toggle")} made one-sided last bake",
                    OffSideEliminationPatch.LastStats)
                : ((string, string)?)null;
    }

    internal static class OffSideEliminationPatch {
        internal static string LastStats;
        internal static int LastUpgraded;

        // Per LayerToTree run; a non-null conflict set means "enabled and armed" to the hot patches.
        // The counters tell "nothing eligible" apart from "the patch never ran".
        [ThreadStatic] private static HashSet<object> conflictingBindings;
        [ThreadStatic] private static object defaultLayer;
        [ThreadStatic] private static int upgraded, considered, layersSeen;
        // Per OptimizeLayer call, straight off VRCFury's own arguments.
        [ThreadStatic] private static object currentLayer;
        [ThreadStatic] private static IDictionary layersByBinding;
        [ThreadStatic] private static bool droppedSideInLayer;
        [ThreadStatic] private static bool postfixWarned;

        internal static void Install(Harmony harmony) {
            ClipCurveCompat.DemandCore();
            ReflectionUtils.Demand(ClipCurveCompat.BindingNormalize, "VFBinding.Normalize(combineRotation)");
            ReflectionUtils.Demand(ClipCurveCompat.BindingTryGetCurrentFloat,
                "VFBinding.TryGetCurrentFloat(root, out value)");

            ToggleTreeCompat.EnsureResolved();
            ReflectionUtils.Demand(ToggleTreeCompat.GetFx, "ControllersService.GetFx()");
            ReflectionUtils.Demand(ToggleTreeCompat.GetDefaultLayer, "FixWriteDefaultsService.GetDefaultLayer()");
            ReflectionUtils.Demand(ToggleTreeCompat.LayerStateMachine, "VFLayer.stateMachine");
            ReflectionUtils.Demand(ToggleTreeCompat.SmStates, "VFStateMachine.states");
            ReflectionUtils.Demand(ToggleTreeCompat.StateMotion, "VFState.motion");

            // OptimizeLayer(layer, bindingsByLayer, layersByBinding, directTree)
            var optimizeLayer = ReflectionUtils.Demand(ToggleTreeCompat.OptimizeLayer,
                "LayerToTreeService.OptimizeLayer(layer, bindingsByLayer, layersByBinding, tree)");
            if (!typeof(IDictionary).IsAssignableFrom(optimizeLayer.GetParameters()[2].ParameterType)) {
                throw new MissingMemberException(
                    "LayerToTreeService.OptimizeLayer layersByBinding dictionary signature");
            }
            // VFMotion Make0LengthClipForState(VFLayer layer, VFState state)
            var makeClip = ReflectionUtils.Demand(ToggleTreeCompat.Make0LengthClipForState,
                "LayerToTreeService.Make0LengthClipForState(layer, state)");
            if (makeClip.ReturnType != ClipCurveCompat.ClipType.BaseType
                || makeClip.GetParameters()[0].ParameterType != optimizeLayer.GetParameters()[0].ParameterType) {
                throw new MissingMemberException(
                    "LayerToTreeService.Make0LengthClipForState(VFLayer, VFState) : VFMotion");
            }

            harmony.Patch(
                ReflectionUtils.Demand(ToggleTreeCompat.LayerToTreeApply, "LayerToTreeService.Apply()"),
                prefix: new HarmonyMethod(typeof(OffSideEliminationPatch), nameof(PrepareForRun)),
                finalizer: new HarmonyMethod(typeof(OffSideEliminationPatch), nameof(EndRun))
            );
            harmony.Patch(
                optimizeLayer,
                prefix: new HarmonyMethod(typeof(OffSideEliminationPatch), nameof(OptimizeLayerPrefix)),
                finalizer: new HarmonyMethod(typeof(OffSideEliminationPatch), nameof(OptimizeLayerFinalizer))
            );
            harmony.Patch(
                makeClip,
                postfix: new HarmonyMethod(typeof(OffSideEliminationPatch), nameof(Make0LengthClipPostfix))
            );
        }

        /**
         * Arms the run just before LayerToTree. Only non-FX controllers are scanned: VRCFury
         * indexes the FX layers itself and hands us the result per layer.
         */
        private static void PrepareForRun() {
            ResetRun();
            upgraded = considered = layersSeen = 0;
            LastUpgraded = 0;
            LastStats = null;
            if (OffSideEliminationModule.Instance?.Enabled != true) return;

            var controllersService = BuildPhaseHooks.GetService("VF.Service.ControllersService");
            var fixWd = BuildPhaseHooks.GetService("VF.Service.FixWriteDefaultsService");
            if (controllersService == null || fixWd == null) {
                LastStats = "no services: " + (controllersService == null ? "controllers " : "")
                                            + (fixWd == null ? "fixWd" : "");
                return;
            }

            try {
                // Bindings any non-FX controller animates always conflict: they keep their own timing.
                var conflicts = new HashSet<object>();
                var fx = ToggleTreeCompat.GetFx.Invoke(controllersService, null);
                foreach (var controller in ClipCurveCompat.UsedControllers(controllersService)) {
                    if (ReferenceEquals(controller, fx)) continue;
                    foreach (var clip in ClipCurveCompat.ClipsFrom(controller)) {
                        if (clip == null) continue;
                        foreach (var binding in ClipCurveCompat.AllBindingsOf(clip)) {
                            conflicts.Add(ClipCurveCompat.Normalize(binding, true));
                        }
                    }
                }
                conflictingBindings = conflicts;
                defaultLayer = ToggleTreeCompat.GetDefaultLayer.Invoke(fixWd, null);
                LastStats = "armed, no candidate layers";
            } catch (Exception e) {
                ResetRun();
                Log.Warn("Off-side elimination fell back to VRCFury: " + e.Message);
            }
        }

        private static Exception EndRun(Exception __exception) {
            ResetRun();
            return __exception;
        }

        private static void ResetRun() {
            conflictingBindings = null;
            defaultLayer = null;
            postfixWarned = false;
            ResetLayer();
        }

        private static void ResetLayer() {
            currentLayer = null;
            layersByBinding = null;
            droppedSideInLayer = false;
        }

        private static void UpdateStats() {
            LastStats = $"candidateLayers={layersSeen} offSidesChecked={considered} oneSided={upgraded}";
        }

        // __0 is the layer being converted, __2 the binding→layers index; both live for this call only.
        private static void OptimizeLayerPrefix(object __0, object __2) {
            currentLayer = __0;
            layersByBinding = __2 as IDictionary;
            droppedSideInLayer = false;
            if (conflictingBindings == null) return;
            layersSeen++;
            UpdateStats();
        }

        private static Exception OptimizeLayerFinalizer(Exception __exception) {
            // Count only converted layers: VRCFury builds both sides before checking the
            // transition conditions, which can still abort the layer.
            if (droppedSideInLayer && __exception == null) {
                upgraded++;
                LastUpgraded = upgraded;
                UpdateStats();
            }
            ResetLayer();
            return __exception;
        }

        /**
         * Drops a side whose zero-length clip only writes rest values no other layer writes.
         * Never both sides (VRCFury would then find no valid bindings and keep the layer), and
         * never when another state has no motion, since that state is already an empty side.
         */
        private static void Make0LengthClipPostfix(object __0, object __1, ref object __result) {
            if (conflictingBindings == null || droppedSideInLayer) return;
            if (currentLayer == null || layersByBinding == null || !ReferenceEquals(__0, currentLayer)) return;

            try {
                // A blendtree side is not a clip; stock conversion keeps it.
                if (!ClipCurveCompat.ClipType.IsInstanceOfType(__result)) return;
                if (!OtherStatesHaveMotions(currentLayer, __1) || !IsRestOnly(__result)) return;
                __result = null;
                droppedSideInLayer = true;
            } catch (Exception e) {
                // Leave the motion untouched; stock two-sided conversion proceeds.
                if (!postfixWarned) {
                    postfixWarned = true;
                    Log.Warn("Off-side elimination fell back to VRCFury: " + e.Message);
                }
            }
        }

        /** True when the layer has at least one other state and every other state has a motion. */
        internal static bool OtherStatesHaveMotions(object layer, object state) {
            var machine = ToggleTreeCompat.LayerStateMachine.GetValue(layer);
            if (machine == null || !(ToggleTreeCompat.SmStates.GetValue(machine) is IEnumerable states)) return false;
            var others = 0;
            foreach (var other in states) {
                if (other == null || ReferenceEquals(other, state)) continue;
                if (ToggleTreeCompat.StateMotion.GetValue(other) == null) return false;
                others++;
            }
            return others > 0;
        }

        private static bool IsRestOnly(object clip) {
            var vfAvatarRoot = ClipCurveCompat.WrapGameObject(BuildPhaseHooks.CurrentAvatarRoot);
            if (vfAvatarRoot == null) return false;
            var curves = ClipCurveCompat.AllCurvesOf(clip);
            if (curves.Length == 0) return false;

            considered++;
            UpdateStats();

            float? RestOf(object binding) =>
                ClipCurveCompat.TryGetRestValue(binding, vfAvatarRoot, out var rest) ? rest : (float?)null;
            foreach (var entry in curves) {
                var binding = ClipCurveCompat.TupleBinding(entry);
                // AAPs and muscles have no resting value to fall back to.
                if (ClipCurveCompat.IsAnimatorBinding(binding)) return false;
                var normalized = ClipCurveCompat.Normalize(binding, true);
                if (conflictingBindings.Contains(normalized)) return false;

                // Two-sided conversion writes rest values OVER lower layers, so this layer must be
                // the only writer; the defaults layer is exempt (it writes the rest value). A binding
                // missing from VRCFury's index was filtered as invalid.
                if (!(layersByBinding[normalized] is IEnumerable writers)) return false;
                foreach (var writer in writers) {
                    if (ReferenceEquals(writer, currentLayer)) continue;
                    if (defaultLayer != null && ReferenceEquals(writer, defaultLayer)) continue;
                    return false;
                }

                if (!NoOpCurveStripPass.IsRestConstant(binding, ClipCurveCompat.TupleCurve(entry), RestOf, out _)) {
                    return false;
                }
            }
            return true;
        }
    }
}
