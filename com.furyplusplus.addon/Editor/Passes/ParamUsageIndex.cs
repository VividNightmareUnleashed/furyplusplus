using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;

namespace FuryPlusPlus {
    /**
     * Which parameters the finished avatar READS (conditions, blendtree parameters, state
     * slots, and driver Copy sources, the read VRCFury's own unused-param detection misses)
     * versus only writes (drivers, menu controls), plus the names dynamics components write.
     */
    internal sealed class ParamUsageIndex {
        internal readonly HashSet<string> Reads = new HashSet<string>();
        internal readonly HashSet<string> DynamicsParams = new HashSet<string>();

        /** Closed-world usage per parameter, for the Int→Bool narrowing check. */
        internal sealed class ParamDetail {
            internal bool UsedAsPuppet;                 // puppet main param or any subParameter slot
            internal bool MenuValueOtherThanOne;        // a Toggle/Button/SubMenu writes ≠ 1
            internal bool HasMenuControl;
            internal bool HasUnsupportedCondition;      // outside {Equals 0/1, NotEqual 0/1, Greater 0, Less 1, If, IfNot}
            internal bool DriverNonBinaryWrite;         // Set ≠ 0/1, or Add/Random/Copy-destination
            internal bool HasDriverWrite;
            internal bool AapTarget;                    // animated as an animator parameter
        }

        internal readonly Dictionary<string, ParamDetail> Details = new Dictionary<string, ParamDetail>();

        private readonly HashSet<Motion> visitedMotions = new HashSet<Motion>();

        private ParamDetail DetailOf(string name) {
            if (!Details.TryGetValue(name, out var detail)) Details[name] = detail = new ParamDetail();
            return detail;
        }

        internal static ParamUsageIndex Build(VRCAvatarDescriptor descriptor) {
            var index = new ParamUsageIndex();
            var layers = (descriptor.baseAnimationLayers ?? new VRCAvatarDescriptor.CustomAnimLayer[0])
                .Concat(descriptor.specialAnimationLayers ?? new VRCAvatarDescriptor.CustomAnimLayer[0]);
            foreach (var layer in layers) {
                if (layer.isDefault || !(layer.animatorController is AnimatorController controller)) continue;
                foreach (var controllerLayer in controller.layers) {
                    if (controllerLayer.stateMachine != null) index.WalkStateMachine(controllerLayer.stateMachine);
                }
            }
            index.WalkMenu(descriptor.expressionsMenu, new HashSet<VRCExpressionsMenu>());
            // Dynamics components live in precompiled DLLs, so AvatarPipelineCompat reads them by reflection.
            foreach (var component in descriptor.gameObject.GetComponentsInChildren<Component>(true)) {
                index.DynamicsParams.UnionWith(AvatarPipelineCompat.GetDynamicsParameterNames(component));
            }
            return index;
        }

        private void WalkStateMachine(AnimatorStateMachine machine) {
            foreach (var transition in machine.anyStateTransitions) AddConditions(transition.conditions);
            foreach (var transition in machine.entryTransitions) AddConditions(transition.conditions);
            foreach (var behaviour in machine.behaviours) AddBehaviour(behaviour);

            foreach (var child in machine.states) {
                var state = child.state;
                if (state == null) continue;
                foreach (var transition in state.transitions) AddConditions(transition.conditions);
                foreach (var behaviour in state.behaviours) AddBehaviour(behaviour);
                if (state.timeParameterActive) AddRead(state.timeParameter);
                if (state.speedParameterActive) AddRead(state.speedParameter);
                if (state.mirrorParameterActive) AddRead(state.mirrorParameter);
                if (state.cycleOffsetParameterActive) AddRead(state.cycleOffsetParameter);
                WalkMotion(state.motion);
            }

            foreach (var child in machine.stateMachines) {
                if (child.stateMachine == null) continue;
                foreach (var transition in machine.GetStateMachineTransitions(child.stateMachine)) {
                    AddConditions(transition.conditions);
                }
                WalkStateMachine(child.stateMachine);
            }
        }

        private void WalkMotion(Motion motion) {
            if (motion is AnimationClip clip) {
                // AAP write: the clip animates an animator parameter directly.
                foreach (var binding in AnimationUtility.GetCurveBindings(clip)) {
                    if (binding.type == typeof(Animator) && string.IsNullOrEmpty(binding.path)) {
                        DetailOf(binding.propertyName).AapTarget = true;
                    }
                }
                return;
            }
            if (!(motion is BlendTree tree) || !visitedMotions.Add(motion)) return;

            if (tree.blendType == BlendTreeType.Direct) {
                foreach (var child in tree.children) AddRead(child.directBlendParameter);
            } else {
                AddRead(tree.blendParameter);
                if (tree.blendType != BlendTreeType.Simple1D) AddRead(tree.blendParameterY);
            }
            foreach (var child in tree.children) WalkMotion(child.motion);
        }

        private void AddBehaviour(StateMachineBehaviour behaviour) {
#if VRCSDK_HAS_FACE_TRACKING
            // Parameter-sourced face tracking blend sets read their source parameter.
            if (behaviour is VRC_AnimatorFaceTrackingBlendshapesSet faceTracking) {
                if (faceTracking.blendSets == null) return;
                foreach (var set in faceTracking.blendSets) {
                    if (set != null && set.type == VRC_AnimatorFaceTrackingBlendshapesSet.SourceType.Parameter) {
                        AddRead(set.sourceParameter);
                    }
                }
                return;
            }
#endif
            if (!(behaviour is VRC_AvatarParameterDriver driver) || driver.parameters == null) return;
            foreach (var parameter in driver.parameters) {
                if (parameter == null) continue;
                if (parameter.type == VRC_AvatarParameterDriver.ChangeType.Copy) AddRead(parameter.source);
                if (string.IsNullOrEmpty(parameter.name)) continue;
                var detail = DetailOf(parameter.name);
                detail.HasDriverWrite = true;
                // Add, Random and Copy-as-destination are unbounded.
                if (parameter.type != VRC_AvatarParameterDriver.ChangeType.Set
                    || (parameter.value != 0 && parameter.value != 1)) {
                    detail.DriverNonBinaryWrite = true;
                }
            }
        }

        private void AddConditions(IEnumerable<AnimatorCondition> conditions) {
            if (conditions == null) return;
            foreach (var condition in conditions) {
                AddRead(condition.parameter);
                if (string.IsNullOrEmpty(condition.parameter)) continue;
                var threshold = condition.threshold;
                var supported = condition.mode switch {
                    AnimatorConditionMode.Equals or AnimatorConditionMode.NotEqual => threshold == 0 || threshold == 1,
                    AnimatorConditionMode.Greater => threshold == 0,
                    AnimatorConditionMode.Less => threshold == 1,
                    AnimatorConditionMode.If or AnimatorConditionMode.IfNot => true,
                    _ => false
                };
                if (!supported) DetailOf(condition.parameter).HasUnsupportedCondition = true;
            }
        }

        private void AddRead(string name) {
            if (!string.IsNullOrEmpty(name)) Reads.Add(name);
        }

        private void WalkMenu(VRCExpressionsMenu menu, HashSet<VRCExpressionsMenu> visited) {
            if (menu == null || !visited.Add(menu) || menu.controls == null) return;
            foreach (var control in menu.controls) {
                if (control == null) continue;
                var mainParam = control.parameter?.name;
                if (!string.IsNullOrEmpty(mainParam)) {
                    var detail = DetailOf(mainParam);
                    detail.HasMenuControl = true;
                    if (control.type == VRCExpressionsMenu.Control.ControlType.RadialPuppet
                        || control.type == VRCExpressionsMenu.Control.ControlType.TwoAxisPuppet
                        || control.type == VRCExpressionsMenu.Control.ControlType.FourAxisPuppet) {
                        detail.UsedAsPuppet = true;
                    } else if (control.value != 1) {
                        detail.MenuValueOtherThanOne = true;
                    }
                }
                if (control.subParameters != null) {
                    foreach (var sub in control.subParameters) {
                        if (string.IsNullOrEmpty(sub?.name)) continue;
                        var detail = DetailOf(sub.name);
                        detail.HasMenuControl = true;
                        detail.UsedAsPuppet = true;
                    }
                }
                if (control.type == VRCExpressionsMenu.Control.ControlType.SubMenu) WalkMenu(control.subMenu, visited);
            }
        }
    }
}
