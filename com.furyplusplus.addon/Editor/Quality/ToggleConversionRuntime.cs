using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor.Animations;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * Per-run snapshot, graph accessors and guards for the toggle→blendtree passes and DBT
     * consolidation. They run right after LayerToTree, so every layer still present is one
     * VRCFury's own optimizer declined.
     */
    internal static class ToggleConversionRuntime {
        internal sealed class Snapshot {
            internal object Fx, LayerControl, ValidateBindings, BindingRoot;
            internal List<Entry> Layers;
        }

        internal sealed class Entry {
            internal object VfLayer;
            /** The layer's root VFStateMachine, or null when it has none. */
            internal object StateMachine;
            internal int Id;
            internal string Name;
            /** Boxed VFBindings: value-equal across layers, so sets compare correctly. */
            internal HashSet<object> Bindings;
            internal bool IsDefaultLayer, Converted;
        }

        /** How the last snapshot went; passes report it so "0 converted" cannot hide a broken run. */
        internal static string LastSnapshotSummary;

        /** Null when a live service is unavailable; callers skip the run. */
        internal static Snapshot Take() {
            var controllersService = BuildPhaseHooks.GetService("VF.Service.ControllersService");
            var layerToTree = BuildPhaseHooks.GetService("VF.Service.LayerToTreeService");
            var layerControl = BuildPhaseHooks.GetService("VF.Service.AnimatorLayerControlOffsetService");
            var fixWd = BuildPhaseHooks.GetService("VF.Service.FixWriteDefaultsService");
            var validateBindings = BuildPhaseHooks.GetService("VF.Service.ValidateBindingsService");
            if (controllersService == null || layerToTree == null || layerControl == null
                || fixWd == null || validateBindings == null) {
                LastSnapshotSummary = "no services: "
                                      + (controllersService == null ? "controllers " : "")
                                      + (layerToTree == null ? "layerToTree " : "")
                                      + (layerControl == null ? "layerControl " : "")
                                      + (fixWd == null ? "fixWd " : "")
                                      + (validateBindings == null ? "validateBindings" : "");
                return null;
            }

            var fx = ToggleTreeCompat.GetFx.Invoke(controllersService, null);
            var defaultLayer = ToggleTreeCompat.GetDefaultLayer.Invoke(fixWd, null);
            var snapshot = new Snapshot {
                Fx = fx,
                LayerControl = layerControl,
                ValidateBindings = validateBindings,
                BindingRoot = ToggleTreeCompat.GetBindingRoot(layerToTree),
                Layers = new List<Entry>()
            };
            foreach (var layer in (IEnumerable)ToggleTreeCompat.GetLayers.Invoke(fx, null)) {
                snapshot.Layers.Add(new Entry {
                    Bindings = BindingsOf(layerToTree, layer),
                    VfLayer = layer,
                    StateMachine = ToggleTreeCompat.LayerStateMachine.GetValue(layer),
                    Id = (int)ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.LayerGetId, layer, null),
                    Name = (string)ToggleTreeCompat.LayerName.GetValue(layer),
                    IsDefaultLayer = defaultLayer != null && ReferenceEquals(defaultLayer, layer)
                });
            }
            snapshot.Layers.Sort((a, b) => a.Id.CompareTo(b.Id));
            var withStates = snapshot.Layers.Count(entry => entry.StateMachine != null);
            var passedGuards = snapshot.Layers.Count(entry => PassesCommonLayerGuards(snapshot, entry));
            LastSnapshotSummary =
                $"layers={snapshot.Layers.Count} withStateMachine={withStates} passedGuards={passedGuards}";
            return snapshot;
        }

        /** LayerToTreeService's own per-layer index (normalized with combineRotation). */
        internal static HashSet<object> BindingsOf(object layerToTree, object layer) =>
            new HashSet<object>(((IEnumerable)ReflectionUtils.InvokeUnwrapped(
                ToggleTreeCompat.GetBindingsAnimatedInLayer, layerToTree, new[] { layer })).Cast<object>());

        /**
         * Converts each matching layer into one shared direct-tree layer (created on the first
         * match) and removes it. Returns the converted layer names.
         */
        internal static List<string> ConvertMatches<TMatch>(Snapshot snapshot, string dbtLayerName,
            Func<Entry, TMatch> tryMatch, Action<TMatch, object> convert) where TMatch : class {
            object dbt = null;
            var converted = new List<string>();
            foreach (var entry in snapshot.Layers) {
                var match = tryMatch(entry);
                if (match == null) continue;
                dbt ??= ToggleTreeCompat.CreateDbtLayer(snapshot.Fx, dbtLayerName);
                convert(match, dbt);
                ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.LayerRemove, entry.VfLayer, null);
                entry.Converted = true;
                converted.Add(entry.Name);
            }
            return converted;
        }

        // ---- VF graph accessors ----

        /** The states of a VFStateMachine, in declaration order. */
        internal static List<object> StatesOf(object stateMachine) => ListOf(ToggleTreeCompat.SmStates, stateMachine);

        internal static List<object> TransitionsOf(object state) => ListOf(ToggleTreeCompat.StateTransitions, state);

        internal static List<object> EntryTransitionsOf(object stateMachine) =>
            ListOf(ToggleTreeCompat.SmEntryTransitions, stateMachine);

        private static List<object> ListOf(PropertyInfo property, object owner) {
            var output = new List<object>();
            if (owner == null) return output;
            foreach (var item in (IEnumerable)property.GetValue(owner)) output.Add(item);
            return output;
        }

        internal static int CountOf(PropertyInfo property, object owner) => CountOf(property.GetValue(owner));

        internal static int CountOf(object collection) {
            switch (collection) {
                case null: return 0;
                case ICollection typed: return typed.Count;
                default: {
                        var count = 0;
                        foreach (var unused in (IEnumerable)collection) count++;
                        return count;
                    }
            }
        }

        internal static object MotionOf(object state) =>
            state == null ? null : ToggleTreeCompat.StateMotion.GetValue(state);

        internal static AnimatorCondition[] ConditionsOf(object transition) =>
            ToggleTreeCompat.TrConditions.GetValue(transition) as AnimatorCondition[]
            ?? Array.Empty<AnimatorCondition>();

        internal static object DestinationOf(object transition) =>
            ToggleTreeCompat.TrDestinationState.GetValue(transition);

        internal static bool IsExit(object transition) => (bool)ToggleTreeCompat.TrIsExit.GetValue(transition);

        internal static bool HasExitTime(object transition) =>
            (bool)ToggleTreeCompat.TrHasExitTime.GetValue(transition);

        internal static float DurationOf(object transition) => (float)ToggleTreeCompat.TrDuration.GetValue(transition);

        /** A zero-duration transition without exit time, to the exit when `exits`, else to a state. */
        internal static bool IsInstant(object transition, bool exits) =>
            IsExit(transition) == exits && !HasExitTime(transition) && DurationOf(transition) == 0;

        // ---- guards ----

        /**
         * LayerToTreeService.OptimizeLayer's layer-shape rejections: full weight, no mask, not
         * additive, not targeted by an Animator Layer Control, no sub-machines, behaviours or
         * any-state transitions, and every state at default playback.
         */
        internal static bool IsPlainLayer(object layer, object machine, object layerControl,
            Func<object, bool> playbackIrrelevant = null) {
            if (machine == null || ToggleTreeCompat.LayerMask.GetValue(layer) != null) return false;
            if (!Mathf.Approximately((float)ToggleTreeCompat.LayerWeight.GetValue(layer), 1f)) return false;
            if ((AnimatorLayerBlendingMode)ToggleTreeCompat.LayerBlendingMode.GetValue(layer)
                == AnimatorLayerBlendingMode.Additive) return false;
            if ((bool)ReflectionUtils.InvokeUnwrapped(
                    ToggleTreeCompat.IsLayerTargeted, layerControl, new[] { layer })) return false;
            if ((bool)ToggleTreeCompat.LayerHasSubMachines.GetValue(layer)) return false;
            if (CountOf(ToggleTreeCompat.SmAnyStateTransitions, machine) != 0
                || CountOf(ToggleTreeCompat.SmBehaviours, machine) != 0) return false;
            return StatesOf(machine).All(state => state != null
                                                  && CountOf(ToggleTreeCompat.StateBehaviours, state) == 0
                                                  && PlaybackAllowed(state, playbackIrrelevant));
        }

        /**
         * Default playback, or a state the caller vouches for: one whose playback settings cannot
         * change what it writes (see ToggleFadePass for the empty In/Out states).
         */
        internal static bool PlaybackAllowed(object state, Func<object, bool> playbackIrrelevant) {
            return HasDefaultPlayback(state) || (playbackIrrelevant != null && playbackIrrelevant(state));
        }

        /** IsPlainLayer for a toggle layer, minus the defaults layer and rotation bindings. */
        internal static bool PassesCommonLayerGuards(Snapshot snapshot, Entry entry,
            Func<object, bool> playbackIrrelevant = null) {
            if (entry.IsDefaultLayer
                || !IsPlainLayer(entry.VfLayer, entry.StateMachine, snapshot.LayerControl, playbackIrrelevant)) {
                return false;
            }
            // Rotations behave differently inside blend trees (stock guard). The index is
            // normalized with combineRotation, so every rotation spelling is this one name.
            return entry.Bindings.All(binding => ClipCurveCompat.PropertyNameOf(binding) != "rotation");
        }

        internal static bool HasDefaultPlayback(object state) {
            return (float)ToggleTreeCompat.StateSpeed.GetValue(state) == 1f
                   && !(bool)ToggleTreeCompat.StateTimeParamActive.GetValue(state)
                   && !(bool)ToggleTreeCompat.StateSpeedParamActive.GetValue(state)
                   && !(bool)ToggleTreeCompat.StateMirror.GetValue(state)
                   && !(bool)ToggleTreeCompat.StateMirrorParamActive.GetValue(state)
                   && (float)ToggleTreeCompat.StateCycleOffset.GetValue(state) == 0f
                   && !(bool)ToggleTreeCompat.StateCycleOffsetParamActive.GetValue(state);
        }

        /**
         * Stock LayerToTree's conflict guard: a remaining layer of higher-or-equal priority
         * animating one of our bindings blocks conversion, since the converted content moves
         * to the end of the stack and would steal that layer's override.
         */
        internal static bool SharesBindingsWithHigherLayer(Snapshot snapshot, Entry entry) {
            return snapshot.Layers.Any(other => other != entry && !other.Converted
                                                && other.Id >= entry.Id
                                                && other.Bindings.Overlaps(entry.Bindings));
        }

        /**
         * Stricter guard for fades: fractional weights write near-rest values instead of
         * nothing, so ANY other layer (defaults layer excepted) on the same binding blocks.
         */
        internal static bool SharesBindingsWithAnyLayer(Snapshot snapshot, Entry entry) {
            return snapshot.Layers.Any(other => other != entry && !other.Converted
                                                && !other.IsDefaultLayer
                                                && other.Bindings.Overlaps(entry.Bindings));
        }

        internal static AnimatorControllerParameter FindParam(Snapshot snapshot, string name) =>
            ToggleTreeCompat.FindParameter(snapshot.Fx, name);

        // ---- conditions ----

        internal static bool ConditionsEqual(AnimatorCondition a, AnimatorCondition b) {
            if (a.parameter != b.parameter || a.mode != b.mode) return false;
            return a.mode == AnimatorConditionMode.If || a.mode == AnimatorConditionMode.IfNot
                   || a.threshold == b.threshold;
        }

        /** Negation as VFCondition.Not emits it for the modes we accept (If/IfNot, Equals/NotEqual). */
        internal static AnimatorCondition? Negate(AnimatorCondition condition) {
            AnimatorConditionMode mode;
            switch (condition.mode) {
                case AnimatorConditionMode.If: mode = AnimatorConditionMode.IfNot; break;
                case AnimatorConditionMode.IfNot: mode = AnimatorConditionMode.If; break;
                case AnimatorConditionMode.Equals: mode = AnimatorConditionMode.NotEqual; break;
                case AnimatorConditionMode.NotEqual: mode = AnimatorConditionMode.Equals; break;
                default: return null;
            }
            // Bool modes carry no threshold.
            var threshold = mode == AnimatorConditionMode.If || mode == AnimatorConditionMode.IfNot
                ? 0f
                : condition.threshold;
            return new AnimatorCondition { parameter = condition.parameter, mode = mode, threshold = threshold };
        }

        // ---- motions ----

        internal static bool MotionHasValidBinding(Snapshot snapshot, object motion) {
            return motion != null && (bool)ReflectionUtils.InvokeUnwrapped(
                ToggleTreeCompat.HasValidBinding, snapshot.ValidateBindings, new[] { motion, snapshot.BindingRoot });
        }

        internal static bool MotionIsStatic(object motion) {
            return motion != null
                   && (bool)ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.MotionIsStatic, motion, null);
        }

        /** The motion's settled state (EvaluateMotion(1), as VRCFury samples toggles), or an empty clip. */
        internal static object LastFrameOrEmpty(object motion, string emptyName) {
            if (motion == null) return ToggleTreeCompat.NewEmptyClip(emptyName);
            return ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.MotionEvaluate, motion, new object[] { 1f });
        }

        /** True when every curve in the motion is a plain float curve (no object swaps, no AAPs). */
        internal static bool MotionIsPlainFloat(object motion) {
            if (motion == null) return true;
            var clips = (IEnumerable)ReflectionUtils.InvokeUnwrapped(
                ToggleTreeCompat.ClipsFromMotion, ToggleTreeCompat.NewClipsIterator(), new[] { motion });
            foreach (var clip in clips) {
                if (clip == null) continue;
                foreach (var entry in ClipCurveCompat.AllCurvesOf(clip)) {
                    if (ClipCurveCompat.IsAnimatorBinding(ClipCurveCompat.TupleBinding(entry))) return false;
                    var curve = ClipCurveCompat.TupleCurve(entry);
                    if (curve == null || !ClipCurveCompat.IsFloat(curve)) return false;
                }
            }
            return true;
        }

        /** A 1D tree on `param` from `atZero` to `atOne`, as a VFMotion. */
        internal static object Tree1D(string name, string param, object atZero, object atOne) {
            var tree = ToggleTreeCompat.Tree1DCreate.Invoke(null, new object[] { name, param });
            ToggleTreeCompat.Tree1DAdd.Invoke(tree, new object[] { 0f, atZero });
            ToggleTreeCompat.Tree1DAdd.Invoke(tree, new object[] { 1f, atOne });
            return ToggleTreeCompat.TreeToMotion(tree);
        }
    }
}
