using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEditor.Animations;
using static FuryPlusPlus.ToggleConversionRuntime;

namespace FuryPlusPlus {
    /**
     * Merges the single-state direct-blendtree FX layers VRCFury's services each create (layer
     * to tree, object-enable markers, physbone reset, force-state trees, …) into one; every
     * animator layer costs every viewer per frame. Runs right after LayerToTree, before
     * AnimatorLayerControlFix finalizes behaviour layer indices. Merge rules:
     *  - shape: one default state holding a non-normalized Direct tree, write defaults on, no
     *    transitions, plus IsPlainLayer; never the defaults layer;
     *  - write bindings disjoint from every layer crossed (in one direct tree overlapping writes
     *    SUM, across layers they override);
     *  - no AAP involvement either way, so moving content earlier cannot change same-frame dataflow.
     */
    internal sealed class DbtConsolidationModule : Module<DbtConsolidationModule> {
        internal override string Id => "dbtConsolidation";
        internal override string DisplayName => "Consolidate blendtree layers";
        internal override ModuleKind Kind => ModuleKind.Quality;
        internal override string SettingsGroup => "Animator layers";
        internal override string Description =>
            "Merges VRCFury's separate single-state direct-blendtree FX layers into one, " +
            "cutting per-frame animator layer overhead.";

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            DbtConsolidationPass.Resolve();
            BuildPhaseHooks.RegisterAfter("LayerToTree", Id, _ => DbtConsolidationPass.Run());
        }

        internal override string ReportStats() => DbtConsolidationPass.LastStats;
        internal override void ResetStats() { DbtConsolidationPass.LastStats = null; DbtConsolidationPass.LastMergedLayers = 0; }

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) =>
            DbtConsolidationPass.LastMergedLayers > 0
                ? ($"-{DbtConsolidationPass.LastMergedLayers} layers last bake", DbtConsolidationPass.LastStats)
                : ((string, string)?)null;
    }

    internal static class DbtConsolidationPass {
        internal static string LastStats;
        internal static int LastMergedLayers;

        internal static void Resolve() {
            ToggleTreeCompat.DemandLayerGraph();
            ReflectionUtils.Demand(ToggleTreeCompat.StateWriteDefaults, "VFState.writeDefaultValues");
            ReflectionUtils.Demand(ToggleTreeCompat.TreeType, "VF.Utils.Controller.VFTree");
            ReflectionUtils.Demand(ToggleTreeCompat.TreeChildren, "VFTree.children");
            ReflectionUtils.Demand(ToggleTreeCompat.TreeAddChild, "VFTree.AddChild(child)");
            ReflectionUtils.Demand(ToggleTreeCompat.TreeBlendType, "VFTree.blendType");
            ReflectionUtils.Demand(ToggleTreeCompat.TreeNormalizedBlendValues, "VFTree.NormalizedBlendValues");
            ReflectionUtils.Demand(ToggleTreeCompat.TreeBlendParameter, "VFTree.BlendParameter");
            ReflectionUtils.Demand(ToggleTreeCompat.TreeBlendParameterY, "VFTree.BlendParameterY");
            ReflectionUtils.Demand(ToggleTreeCompat.ChildMotion, "VFTreeChild.motion");
            ReflectionUtils.Demand(ToggleTreeCompat.ChildDirectBlendParameter, "VFTreeChild.directBlendParameter");
            ClipCurveCompat.DemandCore();
            ReflectionUtils.Demand(ClipCurveCompat.ClipGetAllBindings, "VFClip.GetAllBindings()");
        }

        internal static void Run() {
            var controllersService = BuildPhaseHooks.GetService("VF.Service.ControllersService");
            var layerToTree = BuildPhaseHooks.GetService("VF.Service.LayerToTreeService");
            var layerControl = BuildPhaseHooks.GetService("VF.Service.AnimatorLayerControlOffsetService");
            var fixWd = BuildPhaseHooks.GetService("VF.Service.FixWriteDefaultsService");
            if (controllersService == null || layerToTree == null || layerControl == null || fixWd == null) return;

            try {
                var fx = ToggleTreeCompat.GetFx.Invoke(controllersService, null);
                var defaultLayer = ToggleTreeCompat.GetDefaultLayer.Invoke(fixWd, null);

                // Params any FX clip writes through the animator stream. Humanoid muscles can never
                // collide with a parameter name; including them only makes the guard stricter.
                var aapWritten = new HashSet<string>();
                foreach (var clip in ClipCurveCompat.ClipsFrom(fx)) {
                    if (clip == null) continue;
                    foreach (var binding in ClipCurveCompat.AllBindingsOf(clip)) {
                        if (ClipCurveCompat.IsAnimatorBinding(binding)) {
                            aapWritten.Add(ClipCurveCompat.PropertyNameOf(binding));
                        }
                    }
                }

                var layers = ((IEnumerable)ToggleTreeCompat.GetLayers.Invoke(fx, null)).Cast<object>().ToArray();
                var layerBindings = layers.Select(layer => BindingsOf(layerToTree, layer)).ToArray();
                var trees = layers.Select((layer, index) =>
                    CandidateTree(layer, layerBindings[index], defaultLayer, layerControl, aapWritten)).ToArray();
                var eligible = new HashSet<int>(
                    Enumerable.Range(0, layers.Length).Where(index => trees[index] != null));
                if (eligible.Count < 2) {
                    LastStats = $"mergedLayers=0 (candidates={eligible.Count})";
                    LastMergedLayers = 0;
                    return;
                }

                // The first candidate absorbs every later one that SelectDonors allows.
                var target = eligible.Min();
                var merged = new List<object>();
                foreach (var index in SelectDonors(layerBindings, eligible, target)) {
                    foreach (var child in (IEnumerable)ToggleTreeCompat.TreeChildren.GetValue(trees[index])) {
                        ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.TreeAddChild, trees[target], new[] { child });
                    }
                    merged.Add(layers[index]);
                }
                foreach (var donor in merged) {
                    ReflectionUtils.InvokeUnwrapped(ToggleTreeCompat.LayerRemove, donor, null);
                }

                LastMergedLayers = merged.Count;
                LastStats = $"mergedLayers={merged.Count} (candidates={eligible.Count})";
                if (merged.Count > 0) {
                    Log.Info($"Consolidated {merged.Count + 1} direct-blendtree layers into one " +
                             $"(\"{ToggleTreeCompat.LayerName.GetValue(layers[target])}\").");
                }
            } catch (Exception e) {
                Log.Warn("DBT consolidation skipped: " + e.Message);
            }
        }

        /** The layer's lone direct tree when it can take part in a merge, else null. */
        private static object CandidateTree(object layer, HashSet<object> bindings, object defaultLayer,
            object layerControl, HashSet<string> aapWritten) {
            if (defaultLayer != null && ReferenceEquals(defaultLayer, layer)) return null;
            if ((AnimatorLayerBlendingMode)ToggleTreeCompat.LayerBlendingMode.GetValue(layer)
                != AnimatorLayerBlendingMode.Override) return null;
            var machine = ToggleTreeCompat.LayerStateMachine.GetValue(layer);
            if (!IsPlainLayer(layer, machine, layerControl)) return null;
            var states = StatesOf(machine);
            if (states.Count != 1 || CountOf(ToggleTreeCompat.SmEntryTransitions, machine) != 0) return null;
            var state = states[0];
            if (!(bool)ToggleTreeCompat.StateWriteDefaults.GetValue(state)
                || !ReferenceEquals(ToggleTreeCompat.SmDefaultState.GetValue(machine), state)
                || TransitionsOf(state).Count != 0) return null;
            var tree = MotionOf(state);
            if (!ToggleTreeCompat.TreeType.IsInstanceOfType(tree)
                || (BlendTreeType)ToggleTreeCompat.TreeBlendType.GetValue(tree) != BlendTreeType.Direct
                || (bool)ToggleTreeCompat.TreeNormalizedBlendValues.GetValue(tree)) return null;
            // AAP hygiene both ways: read no AAP-written parameter, write no AAP.
            if (TreeTouchesAaps(tree, aapWritten) || bindings.Any(ClipCurveCompat.IsAnimatorBinding)) return null;
            return tree;
        }

        /**
         * Donor indices for `target`, in layer order: eligible layers whose bindings overlap no
         * layer crossed so far. Every crossed layer keeps its override priority, candidate or not.
         */
        internal static List<int> SelectDonors(IReadOnlyList<HashSet<object>> bindings,
            ISet<int> eligible, int target) {
            var selected = new List<int>();
            var crossed = new HashSet<object>(bindings[target]);
            for (var index = target + 1; index < bindings.Count; index++) {
                if (eligible.Contains(index) && !bindings[index].Overlaps(crossed)) selected.Add(index);
                crossed.UnionWith(bindings[index]);
            }
            return selected;
        }

        /** Walks a VFTree and its nested VFTrees for a blend parameter an FX clip AAP-writes. */
        private static bool TreeTouchesAaps(object root, HashSet<string> aapWritten) {
            var stack = new Stack<object>();
            var seen = new HashSet<object>();
            stack.Push(root);
            while (stack.Count > 0) {
                var tree = stack.Pop();
                if (!seen.Add(tree)) continue;
                var blendType = (BlendTreeType)ToggleTreeCompat.TreeBlendType.GetValue(tree);
                var isDirect = blendType == BlendTreeType.Direct;
                if (!isDirect) {
                    if (aapWritten.Contains((string)ToggleTreeCompat.TreeBlendParameter.GetValue(tree))) return true;
                    if (blendType != BlendTreeType.Simple1D
                        && aapWritten.Contains((string)ToggleTreeCompat.TreeBlendParameterY.GetValue(tree))) {
                        return true;
                    }
                }
                foreach (var child in (IEnumerable)ToggleTreeCompat.TreeChildren.GetValue(tree)) {
                    if (isDirect) {
                        var directParam = (string)ToggleTreeCompat.ChildDirectBlendParameter.GetValue(child);
                        if (!string.IsNullOrEmpty(directParam) && aapWritten.Contains(directParam)) return true;
                    }
                    var childMotion = ToggleTreeCompat.ChildMotion.GetValue(child);
                    if (ToggleTreeCompat.TreeType.IsInstanceOfType(childMotion)) stack.Push(childMotion);
                }
            }
            return false;
        }
    }
}
