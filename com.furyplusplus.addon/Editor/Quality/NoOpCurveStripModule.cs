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
     * property falls back to that same value (WD / the defaults layer), and VRCFury's
     * CleanupEmptyLayers sweeps emptied clips and layers right after. Runs before that phase,
     * on the in-memory clips; unknown rest values block stripping.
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
            var touchedClips = 0;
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
                touchedClips++;
            }

            if (strippedCurves > 0) {
                Log.Info($"Stripped {strippedCurves} no-op curve(s) from {touchedClips} clip(s) " +
                         $"(all writers were resting-value constants). e.g. {string.Join("; ", examples)}");
            }
            LastStrippedCurves = strippedCurves;
            LastStats = strippedCurves == 0 ? null : $"curves={strippedCurves} clips={touchedClips}";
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
