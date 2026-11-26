using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEditor.Animations;
using UnityEngine;
using static FuryPlusPlus.ToggleConversionRuntime;

namespace FuryPlusPlus {
    /**
     * Converts the 3-state layers "Separate Local State" toggles produce (Off default, On Local,
     * On Remote; instant transitions) into one direct-tree entry whose on-motion is a 1D selector
     * on IsLocal. VRCFury's optimizer rejects these ("Contains 3 states"), but with static motions
     * and zero transition times the tree is equivalent: IsLocal is constant per client.
     * Default off: it changes the topology of hand-tested toggles all at once.
     */
    internal sealed class ToggleSeparateLocalModule : Module<ToggleSeparateLocalModule> {
        internal override string Id => "toggleSeparateLocal";
        internal override string DisplayName => "Convert separate-local toggles to blendtrees";
        internal override ModuleKind Kind => ModuleKind.Quality;
        internal override string SettingsGroup => "Animator layers";
        internal override bool DefaultEnabled => false;
        internal override string Description =>
            "Turns 'Separate Local State' toggles into a blendtree branch picked by IsLocal, " +
            "removing one layer per toggle. Toggles still switch instantly and each client sees " +
            "the same content as before.";
        internal override string Details =>
            "Matches toggles with Off, On Local and On Remote states, instant transitions and " +
            "static motions.";

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            ToggleTreeCompat.DemandCore();
            ClipCurveCompat.DemandCore();
            BuildPhaseHooks.RegisterAfter("LayerToTree", Id, _ => ToggleSeparateLocalPass.Run());
        }

        internal override string ReportStats() => ToggleSeparateLocalPass.LastStats;
        internal override void ResetStats() { ToggleSeparateLocalPass.LastStats = null; ToggleSeparateLocalPass.LastConverted = 0; }

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) =>
            ToggleSeparateLocalPass.LastConverted > 0
                ? ($"{Count(ToggleSeparateLocalPass.LastConverted, "toggle")} → blendtree last bake",
                    ToggleSeparateLocalPass.LastStats)
                : ((string, string)?)null;
    }

    internal static class ToggleSeparateLocalPass {
        internal static string LastStats;
        internal static int LastConverted;

        private sealed class Match {
            internal Entry Entry;
            internal object LocalState, RemoteState;
            internal AnimatorCondition OnCondition;
        }

        internal static void Run() {
            LastStats = null;
            try {
                var snapshot = Take();
                if (snapshot == null) return;
                var converted = ConvertMatches(snapshot, "FuryPlusPlus Local/Remote Toggles",
                    entry => TryMatch(snapshot, entry), Convert);
                LastConverted = converted.Count;
                LastStats = $"converted={converted.Count} ({LastSnapshotSummary})";
                if (converted.Count > 0) {
                    Log.Info($"Converted {converted.Count} separate-local toggle layer(s) to blendtree: " +
                             string.Join(", ", converted));
                }
            } catch (Exception e) {
                Log.Warn("Separate-local toggle conversion skipped: " + e.Message);
            }
        }

        private static Match TryMatch(Snapshot snapshot, Entry entry) {
            var machine = entry.StateMachine;
            if (machine == null) return null;
            var states = StatesOf(machine);
            if (states.Count != 3 || CountOf(ToggleTreeCompat.SmEntryTransitions, machine) != 0) return null;
            if (!PassesCommonLayerGuards(snapshot, entry)) return null;

            var off = ToggleTreeCompat.SmDefaultState.GetValue(machine);
            if (off == null || !states.Any(state => ReferenceEquals(state, off)) || MotionOf(off) != null) return null;

            // Off branches instantly to both on-states, each gated on the shared param + IsLocal.
            var offTransitions = TransitionsOf(off);
            if (offTransitions.Count != 2) return null;
            var branches = new List<(object Destination, AnimatorCondition On, AnimatorCondition IsLocal)>();
            foreach (var transition in offTransitions) {
                if (!IsInstant(transition, exits: false)) return null;
                var destination = DestinationOf(transition);
                if (destination == null || ReferenceEquals(destination, off)) return null;
                var conditions = ConditionsOf(transition);
                if (conditions.Length != 2) return null;
                var isLocal = conditions.Where(IsIsLocalCondition).ToArray();
                var other = conditions.Where(condition => !IsIsLocalCondition(condition)).ToArray();
                if (isLocal.Length != 1 || other.Length != 1) return null;
                branches.Add((destination, other[0], isLocal[0]));
            }
            if (branches[0].Destination == branches[1].Destination) return null;
            if (!ConditionsEqual(branches[0].On, branches[1].On)) return null;
            if (branches[0].IsLocal.mode == branches[1].IsLocal.mode) return null;

            var onCondition = branches[0].On;
            if (onCondition.parameter == "IsLocal") return null;
            var parameter = FindParam(snapshot, onCondition.parameter);
            if (parameter == null) return null;
            if (onCondition.mode == AnimatorConditionMode.If) {
                if (parameter.type != AnimatorControllerParameterType.Bool) return null;
            } else if (onCondition.mode == AnimatorConditionMode.NotEqual && onCondition.threshold == 0) {
                if (parameter.type != AnimatorControllerParameterType.Int) return null;
            } else {
                return null;
            }
            // Stock guard: int-typed VRC built-ins are likely >1, so their semantics are unclear.
            if (ToggleTreeCompat.VrchatGlobalParams.Contains(onCondition.parameter)
                && parameter.type == AnimatorControllerParameterType.Int) return null;

            var local = branches.First(branch => branch.IsLocal.mode == AnimatorConditionMode.If);
            var remote = branches.First(branch => branch.IsLocal.mode == AnimatorConditionMode.IfNot);

            // Each on-state holds a static motion and exits instantly on ¬(param ∧ its IsLocal side).
            foreach (var branch in branches) {
                var motion = MotionOf(branch.Destination);
                if (motion != null && !MotionIsStatic(motion)) return null;
                var outgoing = TransitionsOf(branch.Destination);
                if (outgoing.Count != 2) return null;
                if (outgoing.Any(exit => !IsInstant(exit, exits: true) || ConditionsOf(exit).Length != 1)) return null;
                var negatedOn = Negate(branch.On);
                var negatedLocal = Negate(branch.IsLocal);
                if (negatedOn == null || negatedLocal == null) return null;
                var first = ConditionsOf(outgoing[0])[0];
                var second = ConditionsOf(outgoing[1])[0];
                if (!(ConditionsEqual(first, negatedOn.Value) && ConditionsEqual(second, negatedLocal.Value))
                    && !(ConditionsEqual(second, negatedOn.Value) && ConditionsEqual(first, negatedLocal.Value))) {
                    return null;
                }
            }

            if (!MotionHasValidBinding(snapshot, MotionOf(local.Destination))
                && !MotionHasValidBinding(snapshot, MotionOf(remote.Destination))) return null;
            if (SharesBindingsWithHigherLayer(snapshot, entry)) return null;

            return new Match {
                Entry = entry,
                LocalState = local.Destination,
                RemoteState = remote.Destination,
                OnCondition = onCondition
            };
        }

        private static bool IsIsLocalCondition(AnimatorCondition condition) {
            return condition.parameter == "IsLocal"
                   && (condition.mode == AnimatorConditionMode.If || condition.mode == AnimatorConditionMode.IfNot);
        }

        private static void Convert(Match match, object dbt) {
            var layerName = match.Entry.Name;
            var selector = Tree1D($"{layerName} local/remote", "IsLocal",
                LastFrameOrEmpty(MotionOf(match.RemoteState), $"{layerName} (remote off)"),
                LastFrameOrEmpty(MotionOf(match.LocalState), $"{layerName} (local off)"));

            var on = match.OnCondition;
            if (on.mode == AnimatorConditionMode.If) {
                // Off writes nothing, exactly like the original Off state: one-sided add.
                ToggleTreeCompat.DirectAddWeighted.Invoke(dbt, new object[] { on.parameter, selector });
            } else {
                // Int param, on when != 0 (stock's NotEqual→Equals handling).
                var offClip = ToggleTreeCompat.NewEmptyClip($"{layerName} (off)");
                var select = ToggleTreeCompat.EqualsSelect(on.parameter, 0f, offClip, selector);
                ToggleTreeCompat.DirectAddOne.Invoke(dbt, new object[] { select });
            }
        }
    }
}
