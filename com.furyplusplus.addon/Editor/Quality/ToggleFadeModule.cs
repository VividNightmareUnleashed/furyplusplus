using System;
using System.Linq;
using HarmonyLib;
using UnityEditor.Animations;
using UnityEngine;
using static FuryPlusPlus.ToggleConversionRuntime;

namespace FuryPlusPlus {
    /**
     * Converts pure-crossfade transition toggles (Off → empty "On In" → On → empty "On Out",
     * only the transition durations fading) into a time-smoothed float driving a 1D tree,
     * removing one 4-state layer per toggle. VRCFury's optimizer rejects these ("transition
     * with a non-0 duration"). Default off because the feel changes:
     *  - the smoothed ramp is exponential-ish, not the original linear crossfade;
     *  - interrupting mid-fade reverses immediately instead of completing;
     *  - mid-fade values blend from scene rest values, not lower layers (toggles sharing
     *    bindings with any other layer are skipped);
     *  - only symmetric fades (in-time == out-time) convert.
     */
    internal sealed class ToggleFadeModule : Module<ToggleFadeModule> {
        internal override string Id => "toggleFadeTrees";
        internal override string DisplayName => "Convert fade toggles to blendtrees";
        internal override ModuleKind Kind => ModuleKind.Quality;
        internal override string SettingsGroup => "Animator layers";
        internal override bool DefaultEnabled => false;
        internal override string Description =>
            "Turns simple crossfade toggles into a smoothed parameter driving a blendtree, " +
            "removing one layer per toggle. The fade feels slightly different, so judge it on " +
            "your own avatar before leaving this on.";
        internal override string Details =>
            "Matches toggles with empty in and out states, the same fade time both ways and " +
            "static float-only content. The fade eases out instead of moving linearly, and " +
            "interrupting a fade reverses it at once.";

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            ToggleTreeCompat.DemandCore();
            ClipCurveCompat.DemandCore();
            ReflectionUtils.Demand(ToggleTreeCompat.Smooth, "SmoothingService.Smooth(...)");
            BuildPhaseHooks.RegisterAfter("LayerToTree", Id, _ => ToggleFadePass.Run());
        }

        internal override string ReportStats() => ToggleFadePass.LastStats;
        internal override void ResetStats() { ToggleFadePass.LastStats = null; ToggleFadePass.LastConverted = 0; }

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) =>
            ToggleFadePass.LastConverted > 0
                ? ($"{Count(ToggleFadePass.LastConverted, "fade toggle")} converted last bake", ToggleFadePass.LastStats)
                : ((string, string)?)null;
    }

    internal static class ToggleFadePass {
        internal static string LastStats;
        internal static int LastConverted;

        private sealed class Match {
            internal Entry Entry;
            internal object OnState;
            internal AnimatorCondition OnCondition;
            internal float FadeSeconds;
        }

        internal static void Run() {
            LastStats = null;
            try {
                var snapshot = Take();
                if (snapshot == null) return;
                var smoothingService = BuildPhaseHooks.GetService("VF.Service.SmoothingService");
                if (smoothingService == null) return;

                var skippedAsymmetric = 0;
                var converted = ConvertMatches(snapshot, "FuryPlusPlus Fade Toggles",
                    entry => TryMatch(snapshot, entry, ref skippedAsymmetric),
                    (match, dbt) => Convert(snapshot, match, dbt, smoothingService));
                if (converted.Count > 0) {
                    Log.Info($"Converted {converted.Count} fade toggle layer(s) to smoothed blendtree: " +
                             string.Join(", ", converted));
                }
                if (skippedAsymmetric > 0) {
                    Log.Info($"Skipped {skippedAsymmetric} fade toggle(s) with asymmetric in/out times " +
                             "(not converted; stock layers kept).");
                }
                LastConverted = converted.Count;
                LastStats = $"converted={converted.Count} skippedAsymmetric={skippedAsymmetric} " +
                            $"({LastSnapshotSummary})";
            } catch (Exception e) {
                Log.Warn("Fade toggle conversion skipped: " + e.Message);
            }
        }

        private static Match TryMatch(Snapshot snapshot, Entry entry, ref int skippedAsymmetric) {
            var machine = entry.StateMachine;
            if (machine == null) return null;
            var states = StatesOf(machine);
            // VRCFury's default "Transition Out is reverse of Transition In" plays the Out state at
            // speed -1. On an empty state that only leaves by instant, exit-time-free transitions,
            // playback settings change nothing, so they must not reject the layer.
            bool PlaybackIrrelevant(object state) =>
                !MotionHasValidBinding(snapshot, MotionOf(state))
                && TransitionsOf(state).All(transition => !HasExitTime(transition));
            if (states.Count != 4 || !PassesCommonLayerGuards(snapshot, entry, PlaybackIrrelevant)) return null;

            // Off is the effective entry state. Default-on toggles make On the default state and
            // add one unconditional entry transition to Off (ToggleBuilder shape).
            var entryTransitions = EntryTransitionsOf(machine);
            object off;
            if (entryTransitions.Count == 0) {
                off = ToggleTreeCompat.SmDefaultState.GetValue(machine);
            } else if (entryTransitions.Count == 1 && ConditionsOf(entryTransitions[0]).Length == 0) {
                off = DestinationOf(entryTransitions[0]);
            } else {
                return null;
            }
            if (off == null || !states.Any(state => ReferenceEquals(state, off)) || MotionOf(off) != null) return null;

            // Off → In instantly on the bool toggle param; In is empty (pure crossfade).
            if (!TryOnlyTransition(off, out var toIn) || !IsInstant(toIn, exits: false)) return null;
            var toInConditions = ConditionsOf(toIn);
            if (toInConditions.Length != 1 || toInConditions[0].mode != AnimatorConditionMode.If) return null;
            var onCondition = toInConditions[0];
            var parameter = FindParam(snapshot, onCondition.parameter);
            if (parameter == null || parameter.type != AnimatorControllerParameterType.Bool) return null;
            var inState = DestinationOf(toIn);
            if (inState == null || ReferenceEquals(inState, off)) return null;
            if (MotionHasValidBinding(snapshot, MotionOf(inState))) return null;

            // In → On unconditionally ("always"), blending over the fade-in time.
            if (!TryOnlyTransition(inState, out var toOn) || IsExit(toOn) || HasExitTime(toOn)) return null;
            if (!IsAlwaysCondition(snapshot, ConditionsOf(toOn))) return null;
            var onState = DestinationOf(toOn);
            if (onState == null || ReferenceEquals(onState, off) || ReferenceEquals(onState, inState)) return null;
            var fadeIn = DurationOf(toOn);
            if (!HasFixedDuration(toOn)) return null;

            var onMotion = MotionOf(onState);
            if (!MotionIsStatic(onMotion) || !MotionHasValidBinding(snapshot, onMotion)
                || !MotionIsPlainFloat(onMotion)) return null;

            // On → Out when the param drops, blending over the fade-out time; Out is empty.
            if (!TryOnlyTransition(onState, out var toOut) || IsExit(toOut) || HasExitTime(toOut)) return null;
            var toOutConditions = ConditionsOf(toOut);
            if (toOutConditions.Length != 1) return null;
            var negated = Negate(onCondition);
            if (negated == null || !ConditionsEqual(toOutConditions[0], negated.Value)) return null;
            var outState = DestinationOf(toOut);
            if (outState == null || ReferenceEquals(outState, off) || ReferenceEquals(outState, inState)
                || ReferenceEquals(outState, onState)) return null;
            var fadeOut = DurationOf(toOut);
            if (!HasFixedDuration(toOut)) return null;
            if (MotionHasValidBinding(snapshot, MotionOf(outState))) return null;

            // Out → exit unconditionally, instantly.
            if (!TryOnlyTransition(outState, out var toExit) || !IsInstant(toExit, exits: true)) return null;
            if (!IsAlwaysCondition(snapshot, ConditionsOf(toExit))) return null;

            // The default-on variant must point its default state at On.
            if (entryTransitions.Count == 1
                && !ReferenceEquals(ToggleTreeCompat.SmDefaultState.GetValue(machine), onState)) return null;

            if (Math.Abs(fadeIn - fadeOut) > 0.001f) {
                skippedAsymmetric++;
                return null;
            }
            if (SharesBindingsWithAnyLayer(snapshot, entry)) return null;

            return new Match { Entry = entry, OnState = onState, OnCondition = onCondition, FadeSeconds = fadeIn };
        }

        /** The state's single outgoing transition; false when it has none or several. */
        private static bool TryOnlyTransition(object state, out object transition) {
            var transitions = TransitionsOf(state);
            transition = transitions.Count == 1 ? transitions[0] : null;
            return transitions.Count == 1;
        }

        private static bool HasFixedDuration(object transition) =>
            (bool)ToggleTreeCompat.TrHasFixedDuration.GetValue(transition);

        private static bool IsAlwaysCondition(Snapshot snapshot, AnimatorCondition[] conditions) =>
            IsAlwaysCondition(conditions, name => FindParam(snapshot, name));

        /** VFAvatarController.Always(): `VF_<n>_One > 0` on a float that defaults above 0. */
        internal static bool IsAlwaysCondition(
            AnimatorCondition[] conditions,
            Func<string, AnimatorControllerParameter> findParam
        ) {
            if (conditions.Length != 1) return false;
            var condition = conditions[0];
            if (condition.mode != AnimatorConditionMode.Greater || condition.threshold != 0) return false;
            if (!ToggleTreeCompat.AlwaysOneParamName.IsMatch(condition.parameter)) return false;
            var parameter = findParam(condition.parameter);
            return parameter != null
                   && parameter.type == AnimatorControllerParameterType.Float
                   && parameter.defaultFloat > 0;
        }

        private static void Convert(Snapshot snapshot, Match match, object dbt, object smoothingService) {
            var layerName = match.Entry.Name;
            var param = match.OnCondition.parameter;
            var parameter = FindParam(snapshot, param);
            var def = parameter != null && parameter.defaultBool ? 1f : 0f;

            string blendParam;
            if (match.FadeSeconds <= 0) {
                blendParam = param;
            } else {
                var target = ToggleTreeCompat.MakeVfaFloat(param, def);
                var smoothed = ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.Smooth, smoothingService,
                    new object[] {
                        dbt, $"fadeToggle/{layerName}", target, match.FadeSeconds,
                        /* useAcceleration */ false, /* minSupported */ 0f, /* maxSupported */ float.MaxValue
                    });
                blendParam = ToggleTreeCompat.ParamName(smoothed);
            }

            var onFrame = LastFrameOrEmpty(MotionOf(match.OnState), $"{layerName} (on)");
            var fadeTree = Tree1D($"{layerName} fade", blendParam,
                ToggleTreeCompat.NewEmptyClip($"{layerName} (off)"), onFrame);
            ToggleTreeCompat.DirectAddOne.Invoke(dbt, new object[] { fadeTree });
        }
    }
}
