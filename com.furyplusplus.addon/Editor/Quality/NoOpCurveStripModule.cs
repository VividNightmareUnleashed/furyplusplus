using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEditor.Animations;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * Strips float curves that only ever write the avatar's rest value, when EVERY writer of
     * that binding across all used controllers is such a constant. With all of them gone the
     * property falls back to that same value (WD / the defaults layer). Runs right before
     * VRCFury's CleanupEmptyLayers, on the in-memory clips; unknown rest values block stripping.
     * A layer the strip leaves with only empty clips is removed here: CleanupEmptyLayers would
     * delete it on upload but keep it in test builds as a "(NO VALID ANIMATIONS)" warning about
     * broken paths, which does not apply.
     */
    internal sealed class NoOpCurveStripModule : Module<NoOpCurveStripModule> {
        internal override string Id => "noOpCurveStrip";
        internal override string DisplayName => "Strip no-op animation curves";
        internal override ModuleKind Kind => ModuleKind.Quality;
        internal override string SettingsGroup => "Animation clips";
        internal override string Description =>
            "Removes curves that only ever write a property's resting value, so clips are smaller " +
            "and fewer writes run every frame after blendtree conversion.";

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            NoOpCurveStripPass.Resolve();
            BuildPhaseHooks.RegisterBefore("CleanupEmptyLayers", Id, _ => NoOpCurveStripPass.Run());
        }

        internal override string ReportStats() => NoOpCurveStripPass.LastStats;
        internal override void ResetStats() { NoOpCurveStripPass.LastStats = null; NoOpCurveStripPass.LastStrippedCurves = 0; }

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) =>
            NoOpCurveStripPass.LastStrippedCurves > 0
                ? ($"{Count(NoOpCurveStripPass.LastStrippedCurves, "curve")} stripped last bake",
                    NoOpCurveStripPass.LastStats)
                : ((string, string)?)null;
    }

    internal static class NoOpCurveStripPass {
        internal static string LastStats;
        internal static int LastStrippedCurves;

        internal static void Resolve() {
            ClipCurveCompat.DemandCore();
            ReflectionUtils.Demand(ClipCurveCompat.ClipSetCurves, "VFClip.SetCurves(curves)");
            ReflectionUtils.Demand(ClipCurveCompat.BindingTryGetCurrentFloat,
                "VFBinding.TryGetCurrentFloat(root, out value)");
            ToggleTreeCompat.EnsureResolved();
            ReflectionUtils.Demand(ToggleTreeCompat.LayerBlendingMode, "VFLayer.blendingMode");
            ReflectionUtils.Demand(ToggleTreeCompat.LayerType, "VFLayer");
            ReflectionUtils.Demand(ClipCurveCompat.ControllerGetLayers, "VFController.GetLayers()");
            ReflectionUtils.Demand(ClipCurveCompat.BindingNormalize, "VFBinding.Normalize(bool)");
            ReflectionUtils.Demand(ToggleTreeCompat.GetDefaultClip, "FixWriteDefaultsService.GetDefaultClip()");
            // Removing the layers the strip empties.
            ReflectionUtils.Demand(ToggleTreeCompat.LayerName, "VFLayer.name");
            ReflectionUtils.Demand(ToggleTreeCompat.LayerStateMachine, "VFLayer.stateMachine");
            ReflectionUtils.Demand(ToggleTreeCompat.LayerHasSubMachines, "VFLayer.hasSubMachines");
            ReflectionUtils.Demand(ToggleTreeCompat.LayerRemove, "VFLayer.Remove()");
            ReflectionUtils.Demand(ToggleTreeCompat.IsLayerTargeted,
                "AnimatorLayerControlOffsetService.IsLayerTargeted(VFLayer)");
            ReflectionUtils.Demand(ToggleTreeCompat.SmStates, "VFStateMachine.states");
            ReflectionUtils.Demand(ToggleTreeCompat.SmBehaviours, "VFStateMachine.behaviours");
            ReflectionUtils.Demand(ToggleTreeCompat.StateBehaviours, "VFState.behaviours");
        }

        internal static void Run() {
            var vfAvatarRoot = ClipCurveCompat.WrapGameObject(BuildPhaseHooks.CurrentAvatarRoot);
            var controllersService = BuildPhaseHooks.GetService("VF.Service.ControllersService");
            var fixWd = BuildPhaseHooks.GetService("VF.Service.FixWriteDefaultsService");
            if (vfAvatarRoot == null || controllersService == null || fixWd == null) return;
            var defaultClip = ToggleTreeCompat.GetDefaultClip.Invoke(fixWd, null);

            // In-memory VFClips: identity is reference identity.
            var clips = new HashSet<object>();
            var additiveClips = new HashSet<object>();
            foreach (var controller in ClipCurveCompat.UsedControllers(controllersService)) {
                foreach (var clip in ClipCurveCompat.ClipsFrom(controller)) {
                    if (clip != null) clips.Add(clip);
                }
                additiveClips.UnionWith(AdditiveClipsFrom(controller));
            }

            // A binding strips only when every writer, in any clip, is a rest-value constant.
            // Boxed VFBindings are value-equal across clips.
            var blocked = new HashSet<object>();
            var candidates = new List<(object Clip, object Binding, float Value)>();
            var restCache = new Dictionary<object, float?>();
            float? RestOf(object binding) {
                if (!restCache.TryGetValue(binding, out var rest)) {
                    rest = ClipCurveCompat.TryGetRestValue(binding, vfAvatarRoot, out var known) ? known : (float?)null;
                    restCache[binding] = rest;
                }
                return rest;
            }
            foreach (var clip in clips) {
                // An additive rest-value curve still adds a delta; AAPs and muscles have no rest value.
                var additive = additiveClips.Contains(clip);
                foreach (var entry in ClipCurveCompat.AllCurvesOf(clip)) {
                    var binding = ClipCurveCompat.TupleBinding(entry);
                    if (!additive && !ClipCurveCompat.IsAnimatorBinding(binding)
                        && IsRestConstant(binding, ClipCurveCompat.TupleCurve(entry), RestOf, out var value)) {
                        candidates.Add((clip, binding, value));
                    } else {
                        blocked.Add(ClipCurveCompat.Normalize(binding, true));
                    }
                }
            }

            // Never proxies or the defaults clip. SetCurves marks a clip changed-from-source, so a
            // clip that keeps all its curves stays untouched and can still alias its user asset.
            var strippedCurves = 0;
            var touchedClips = new HashSet<object>();
            var examples = new List<string>();
            var byClip = candidates
                .Where(candidate => !blocked.Contains(ClipCurveCompat.Normalize(candidate.Binding, true))
                                    && !ReferenceEquals(candidate.Clip, defaultClip))
                .GroupBy(candidate => candidate.Clip);
            foreach (var group in byClip) {
                if (ClipCurveCompat.IsProxyClip(group.Key)) continue;
                var removals = group.ToList();
                var batch = ClipCurveCompat.NewCurveBatch();
                foreach (var removal in removals) {
                    // A null curve is SetCurves' "remove this binding".
                    ClipCurveCompat.AddToBatch(batch, removal.Binding, null);
                    if (examples.Count < 8) {
                        examples.Add($"{ClipCurveCompat.DebugPathOf(removal.Binding)}/" +
                                     $"{ClipCurveCompat.PropertyNameOf(removal.Binding)}={removal.Value}");
                    }
                }
                ClipCurveCompat.SetCurves(group.Key, batch);
                strippedCurves += removals.Count;
                touchedClips.Add(group.Key);
            }

            var removedLayers = RemoveEmptiedLayers(controllersService, touchedClips);
            if (strippedCurves > 0) {
                Log.Info($"Stripped {strippedCurves} no-op curve(s) from {touchedClips.Count} clip(s) " +
                         $"(all writers were resting-value constants)" +
                         (removedLayers.Count > 0
                             ? $" and removed {removedLayers.Count} layer(s) left with nothing to animate " +
                               $"({string.Join(", ", removedLayers)})"
                             : "") +
                         $". e.g. {string.Join("; ", examples)}");
            }
            LastStrippedCurves = strippedCurves;
            LastStats = strippedCurves == 0
                ? null
                : $"curves={strippedCurves} clips={touchedClips.Count}"
                  + (removedLayers.Count > 0 ? $" emptiedLayers={removedLayers.Count}" : "");
        }

        /**
         * Removes the layers whose clips the strip emptied and that hold nothing else: no
         * behaviours, no sub-machines, no proxy clips, and no Animator Layer Control aimed at
         * them. Such a layer writes nothing, the same verdict CleanupEmptyLayers reaches next.
         */
        private static List<string> RemoveEmptiedLayers(object controllersService, HashSet<object> touchedClips) {
            var removed = new List<string>();
            if (touchedClips.Count == 0) return removed;
            var layerControl = BuildPhaseHooks.GetService("VF.Service.AnimatorLayerControlOffsetService");
            if (layerControl == null) return removed;
            foreach (var controller in ClipCurveCompat.UsedControllers(controllersService)) {
                var layers = ((IEnumerable)ClipCurveCompat.ControllerGetLayers.Invoke(controller, null))
                    .Cast<object>().ToList();
                foreach (var layer in layers) {
                    if (!IsEmptiedByStrip(controller, layer, touchedClips, layerControl)) continue;
                    removed.Add((string)ToggleTreeCompat.LayerName.GetValue(layer));
                    ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.LayerRemove, layer, null);
                }
            }
            return removed;
        }

        private static bool IsEmptiedByStrip(object controller, object layer, HashSet<object> touchedClips,
            object layerControl) {
            var machine = ToggleTreeCompat.LayerStateMachine.GetValue(layer);
            if (machine == null || (bool)ToggleTreeCompat.LayerHasSubMachines.GetValue(layer)) return false;
            if (ToggleConversionRuntime.CountOf(ToggleTreeCompat.SmBehaviours, machine) != 0) return false;
            if (ToggleConversionRuntime.StatesOf(machine)
                .Any(state => ToggleConversionRuntime.CountOf(ToggleTreeCompat.StateBehaviours, state) != 0)) {
                return false;
            }
            if ((bool)ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.IsLayerTargeted, layerControl,
                    new[] { layer })) return false;
            var selection = Array.CreateInstance(ToggleTreeCompat.LayerType, 1);
            selection.SetValue(layer, 0);
            var clips = ((IEnumerable)ClipCurveCompat.ControllerGetClips.Invoke(controller, new object[] { selection }))
                .Cast<object>().ToList();
            return clips.Count > 0
                   && clips.Any(touchedClips.Contains)
                   && clips.All(clip => !ClipCurveCompat.IsProxyClip(clip) && ClipCurveCompat.AllCurvesOf(clip).Length == 0);
        }

        internal static IEnumerable<object> AdditiveClipsFrom(object controller) {
            foreach (var layer in (IEnumerable)ClipCurveCompat.ControllerGetLayers.Invoke(controller, null)) {
                if ((AnimatorLayerBlendingMode)ToggleTreeCompat.LayerBlendingMode.GetValue(layer)
                    != AnimatorLayerBlendingMode.Additive) continue;
                var selection = Array.CreateInstance(ToggleTreeCompat.LayerType, 1);
                selection.SetValue(layer, 0);
                foreach (var clip in (IEnumerable)ClipCurveCompat.ControllerGetClips.Invoke(
                             controller, new object[] { selection })) yield return clip;
            }
        }

        /**
         * True when the curve is a constant float curve (see IsConstant) equal to the binding's
         * rest value; `restOf` returns null for an unknown rest value. Shared with off-side elimination.
         */
        internal static bool IsRestConstant(object binding, object curve, Func<object, float?> restOf,
            out float value) {
            value = 0;
            if (curve == null || !ClipCurveCompat.IsFloat(curve)) return false;
            var floatCurve = ClipCurveCompat.FloatCurveOf(curve);
            if (floatCurve == null || !IsConstant(floatCurve, out value)) return false;
            var rest = restOf(binding);
            return rest != null && ValuesMatch(ClipCurveCompat.PropertyNameOf(binding), value, rest.Value);
        }

        /** Every key has the same value and, with several keys, zero tangents (no overshoot). */
        internal static bool IsConstant(AnimationCurve curve, out float value) {
            value = 0;
            var keys = curve.keys;
            if (keys.Length == 0) return false;
            value = keys[0].value;
            foreach (var key in keys) {
                if (!key.value.Equals(value)) return false;
            }
            if (keys.Length > 1) {
                foreach (var key in keys) {
                    if (key.inTangent != 0 || key.outTangent != 0) return false;
                }
            }
            return true;
        }

        internal static bool ValuesMatch(string propertyName, float curveValue, float restValue) {
            if (curveValue.Equals(restValue)) return true;
            // Blendshape weights round-trip through floats; VRCFury compares them approximately too.
            return propertyName != null
                   && propertyName.StartsWith("blendShape.")
                   && Mathf.Approximately(curveValue, restValue);
        }
    }
}
