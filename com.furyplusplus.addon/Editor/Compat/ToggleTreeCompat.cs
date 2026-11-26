using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace FuryPlusPlus {
    /**
     * VRCFury's detached animator model for the layer-rewriting quality modules: VFLayer →
     * VFStateMachine → VFState → VFTransition plus VFTree/VFClip motions, all travelling as
     * `object` (AnimatorCondition is the one Unity type VRCFury still stores verbatim).
     * Members stay null when unresolved; consumers Demand what they use from Install().
     */
    internal static class ToggleTreeCompat {
        private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags AllFlags = InstanceFlags | BindingFlags.Static;
        private static bool resolved;

        // Services and controllers
        internal static MethodInfo GetFx, GetLayers, LayerToTreeApply, GetBindingsAnimatedInLayer, OptimizeLayer,
            Make0LengthClipForState, IsLayerTargeted, GetDefaultLayer, GetDefaultClip, HasValidBinding, Smooth;
        internal static FieldInfo LayerAvatarObject;
        internal static Type AvatarControllerType;
        internal static MethodInfo NewLayer, ControllerOne, ControllerTryGetParam, ControllerGetOrCreateFloat,
            ParamSave;
        internal static PropertyInfo ControllerParameters;

        // VFLayer
        internal static Type LayerType;
        internal static MethodInfo NewState, LayerRemove, LayerGetId;
        internal static PropertyInfo LayerWeight, LayerName, LayerMask, LayerBlendingMode, LayerStateMachine,
            LayerHasSubMachines;

        // VFStateMachine, VFState, VFTransition
        internal static PropertyInfo SmStates, SmDefaultState, SmEntryTransitions, SmAnyStateTransitions, SmBehaviours;
        internal static PropertyInfo StateMotion, StateTransitions, StateBehaviours, StateName, StateWriteDefaults,
            StateTimeParamActive, StateSpeedParamActive, StateSpeed, StateMirror, StateMirrorParamActive,
            StateCycleOffset, StateCycleOffsetParamActive;
        internal static MethodInfo StateWithAnimation, BehavioursAdd, BehavioursGet;
        internal static Type TransitionType;
        internal static PropertyInfo TrConditions, TrDestinationState, TrIsExit, TrHasExitTime, TrDuration,
            TrHasFixedDuration;

        // Motions and blend trees
        internal static Type MotionType, ClipsIteratorType, TreeType, TreeChildType;
        internal static MethodInfo MotionIsStatic, MotionEvaluate, ClipsFromMotion, DirectCreate, DirectAddWeighted,
            DirectAddOne, Tree1DCreate, Tree1DAdd, TreeToMotionOp, TreeAddChild, TreeCreate;
        internal static PropertyInfo TreeChildren, TreeBlendType, TreeNormalizedBlendValues, TreeBlendParameter,
            TreeBlendParameterY;
        internal static FieldInfo ChildMotion, ChildDirectBlendParameter, ChildThreshold;
        private static MethodInfo clipCreate;

        // Parameters and BlendtreeMath
        internal static MethodInfo MathEquals, VfaSetDefault, FloatOrBoolFromFloat;
        internal static PropertyInfo FloatBoolCreate, VfaParamName;
        internal static ConstructorInfo VfaParamCtor;
        /** VRC built-ins that may legitimately exceed 1 as ints (FullControllerBuilder.VRChatGlobalParams). */
        internal static ISet<string> VrchatGlobalParams;

        /** VRCFury's always-one float (VF_<n>_One); VFAvatarController.Always() is `One > 0`. */
        internal static readonly Regex AlwaysOneParamName = new Regex(@"^VF_\d+_One$");

        internal static void EnsureResolved() {
            if (resolved) return;
            resolved = true;

            var controllersServiceType = ReflectionUtils.FindType("VF.Service.ControllersService");
            var vfControllerType = ReflectionUtils.FindType("VF.Utils.Controller.VFController");
            AvatarControllerType = ReflectionUtils.FindType("VF.Utils.VFAvatarController");
            LayerType = ReflectionUtils.FindType("VF.Utils.Controller.VFLayer");
            var layerToTreeType = ReflectionUtils.FindType("VF.Service.LayerToTreeService");
            LayerToTreeApply = ReflectionUtils.FindNoArgVoid(layerToTreeType, "Apply");
            MotionType = ReflectionUtils.FindType("VF.Utils.Controller.VFMotion");
            if (controllersServiceType == null || vfControllerType == null || LayerType == null || MotionType == null) {
                return;
            }

            var stateMachineType = ReflectionUtils.FindType("VF.Utils.Controller.VFStateMachine");
            var stateType = ReflectionUtils.FindType("VF.Utils.Controller.VFState");
            var transitionBaseType = ReflectionUtils.FindType("VF.Utils.Controller.VFTransitionBase");
            var fixWdType = ReflectionUtils.FindType("VF.Service.FixWriteDefaultsService");
            var vfaParamType = ReflectionUtils.FindType("VF.Utils.Controller.VFAParam");
            var floatOrBoolType = ReflectionUtils.FindType("VF.Utils.FloatOrBool");
            var conditionType = ReflectionUtils.FindType("VF.Utils.BlendtreeMath+Condition");
            // The blendtree builders stayed in VF.Utils; the model types live in VF.Utils.Controller.
            var treeBaseType = ReflectionUtils.FindType("VF.Utils.VFBlendTree");
            var directType = ReflectionUtils.FindType("VF.Utils.VFBlendTreeDirect");
            var tree1DType = ReflectionUtils.FindType("VF.Utils.VFBlendTree1D");
            var behaviourContainerType = ReflectionUtils.FindType("VF.Utils.Controller.VFBehaviourContainer");
            TransitionType = ReflectionUtils.FindType("VF.Utils.Controller.VFTransition");
            TreeType = ReflectionUtils.FindType("VF.Utils.Controller.VFTree");
            TreeChildType = ReflectionUtils.FindType("VF.Utils.Controller.VFTreeChild");
            ClipsIteratorType = ReflectionUtils.FindType("VF.Utils.AnimatorIterator+Clips");

            GetFx = Method(controllersServiceType, "GetFx", 0);
            GetLayers = Method(vfControllerType, "GetLayers", 0);
            NewLayer = Method(AvatarControllerType, "NewLayer", 2);
            ControllerOne = ReflectionUtils.FindUniqueMethod(AvatarControllerType, "One",
                method => method.GetParameters().Length == 0 && method.ReturnType == vfaParamType);
            NewState = Method(LayerType, "NewState", 1);
            LayerRemove = ReflectionUtils.FindNoArgVoid(LayerType, "Remove");
            LayerGetId = Method(LayerType, "GetLayerId", 0);
            LayerWeight = Prop(LayerType, "weight", AllFlags);
            LayerName = Prop(LayerType, "name", AllFlags);
            LayerMask = Prop(LayerType, "mask", AllFlags);
            LayerBlendingMode = Prop(LayerType, "blendingMode", AllFlags);
            LayerStateMachine = Prop(LayerType, "stateMachine", AllFlags);
            LayerHasSubMachines = Prop(LayerType, "hasSubMachines", AllFlags);
            GetBindingsAnimatedInLayer = Method(layerToTreeType, "GetBindingsAnimatedInLayer", 1);
            OptimizeLayer = Method(layerToTreeType, "OptimizeLayer", 4);
            Make0LengthClipForState = Method(layerToTreeType, "Make0LengthClipForState", 2);
            LayerAvatarObject = layerToTreeType?.GetField("avatarObject", InstanceFlags);
            IsLayerTargeted = Method(
                ReflectionUtils.FindType("VF.Service.AnimatorLayerControlOffsetService"), "IsLayerTargeted", 1);
            GetDefaultLayer = Method(fixWdType, "GetDefaultLayer", 0);
            GetDefaultClip = Method(fixWdType, "GetDefaultClip", 0);

            SmStates = Prop(stateMachineType, "states");
            SmDefaultState = Prop(stateMachineType, "defaultState");
            SmEntryTransitions = Prop(stateMachineType, "entryTransitions");
            SmAnyStateTransitions = Prop(stateMachineType, "anyStateTransitions");
            SmBehaviours = Prop(stateMachineType, "behaviours");
            StateMotion = Prop(stateType, "motion");
            StateTransitions = Prop(stateType, "transitions");
            StateBehaviours = Prop(stateType, "behaviours");
            StateName = Prop(stateType, "name");
            StateWriteDefaults = Prop(stateType, "writeDefaultValues");
            StateTimeParamActive = Prop(stateType, "timeParameterActive");
            StateSpeedParamActive = Prop(stateType, "speedParameterActive");
            StateSpeed = Prop(stateType, "speed");
            StateMirror = Prop(stateType, "mirror");
            StateMirrorParamActive = Prop(stateType, "mirrorParameterActive");
            StateCycleOffset = Prop(stateType, "cycleOffset");
            StateCycleOffsetParamActive = Prop(stateType, "cycleOffsetParameterActive");
            StateWithAnimation = ReflectionUtils.FindUniqueMethod(stateType, "WithAnimation",
                method => method.GetParameters().Length == 1 && method.GetParameters()[0].ParameterType == MotionType);
            BehavioursAdd = ReflectionUtils.FindUniqueMethod(behaviourContainerType, "AddBehaviour", InstanceFlags,
                method => method.IsGenericMethodDefinition && method.GetParameters().Length == 1);
            BehavioursGet = ReflectionUtils.FindUniqueMethod(behaviourContainerType, "GetBehaviours", InstanceFlags,
                method => method.IsGenericMethodDefinition && method.GetParameters().Length == 0);
            TrConditions = Prop(transitionBaseType, "conditions");
            TrDestinationState = Prop(transitionBaseType, "destinationState");
            TrIsExit = Prop(transitionBaseType, "isExit");
            TrHasExitTime = Prop(TransitionType, "hasExitTime");
            TrDuration = Prop(TransitionType, "duration");
            TrHasFixedDuration = Prop(TransitionType, "hasFixedDuration");

            MotionIsStatic = ReflectionUtils.FindUniqueMethod(MotionType, "IsStatic", InstanceFlags,
                method => method.GetParameters().Length == 0);
            MotionEvaluate = ReflectionUtils.FindUniqueMethod(MotionType, "EvaluateMotion", InstanceFlags,
                method => method.GetParameters().Length == 1);
            HasValidBinding = ReflectionUtils.FindUniqueMethod(
                ReflectionUtils.FindType("VF.Service.ValidateBindingsService"), "HasValidBinding", method => {
                    var parameters = method.GetParameters();
                    return parameters.Length == 2
                           && parameters[0].ParameterType == MotionType
                           && parameters[1].ParameterType.FullName == "VF.Utils.VFGameObject";
                });
            clipCreate = StaticMethod(ReflectionUtils.FindType("VF.Utils.Controller.VFClip"), "Create", 1);
            // Clips inherits From(VFMotion) from MotionIterator<VFClip>, so include inherited members.
            ClipsFromMotion = ReflectionUtils.FindUniqueMethod(ClipsIteratorType, "From", InstanceFlags,
                method => !method.ContainsGenericParameters
                          && method.GetParameters().Length == 1
                          && method.GetParameters()[0].ParameterType == MotionType);
            DirectCreate = StaticMethod(directType, "Create", 1);
            DirectAddWeighted = ReflectionUtils.FindUniqueMethod(directType, "Add",
                method => method.GetParameters().Length == 2
                          && method.GetParameters()[0].ParameterType == typeof(string));
            DirectAddOne = ReflectionUtils.FindUniqueMethod(directType, "Add",
                method => method.GetParameters().Length == 1 && method.GetParameters()[0].ParameterType == MotionType);
            Tree1DCreate = StaticMethod(tree1DType, "Create", 2);
            Tree1DAdd = ReflectionUtils.FindUniqueMethod(tree1DType, "Add",
                method => method.GetParameters().Length == 2
                          && method.GetParameters()[0].ParameterType == typeof(float));
            TreeToMotionOp = ReflectionUtils.FindUniqueMethod(treeBaseType, "op_Implicit",
                method => method.IsStatic
                          && method.ReturnType == MotionType
                          && method.GetParameters().Length == 1
                          && method.GetParameters()[0].ParameterType == treeBaseType);
            TreeChildren = Prop(TreeType, "children");
            TreeAddChild = Method(TreeType, "AddChild", 1);
            TreeBlendType = Prop(TreeType, "blendType");
            TreeNormalizedBlendValues = Prop(TreeType, "NormalizedBlendValues");
            TreeBlendParameter = Prop(TreeType, "BlendParameter");
            TreeBlendParameterY = Prop(TreeType, "BlendParameterY");
            TreeCreate = StaticMethod(TreeType, "Create", 4);
            ChildMotion = TreeChildType?.GetField("motion", InstanceFlags);
            ChildDirectBlendParameter = TreeChildType?.GetField("directBlendParameter", InstanceFlags);
            ChildThreshold = TreeChildType?.GetField("threshold", InstanceFlags);

            // Parameters are VFAParam entries; FindParameter/ParametersOf convert back through Save().
            if (vfaParamType != null) {
                ControllerTryGetParam = ReflectionUtils.FindMethodWithSignature(vfControllerType, "TryGetParam",
                    typeof(bool), typeof(string), vfaParamType.MakeByRefType());
                var parameters = vfControllerType.GetProperty("parameters", InstanceFlags);
                ControllerParameters = parameters?.PropertyType == vfaParamType.MakeArrayType() ? parameters : null;
                VfaParamCtor = vfaParamType.GetConstructor(InstanceFlags, null,
                    new[] { typeof(string), typeof(UnityEngine.AnimatorControllerParameterType) }, null);
                VfaParamName = vfaParamType.GetProperty("name", InstanceFlags);
                if (VfaParamName?.PropertyType != typeof(string)) VfaParamName = null;
            }
            ParamSave = ReflectionUtils.FindUniqueMethod(vfaParamType, "Save",
                method => !method.IsStatic && method.GetParameters().Length == 0
                          && method.ReturnType == typeof(UnityEngine.AnimatorControllerParameter));
            ControllerGetOrCreateFloat = ReflectionUtils.FindMethodWithSignature(
                vfControllerType, "GetOrCreateFloat", vfaParamType, typeof(string), floatOrBoolType);
            VfaSetDefault = ReflectionUtils.FindMethodWithSignature(
                vfaParamType, "SetDefault", typeof(void), floatOrBoolType);
            FloatOrBoolFromFloat = floatOrBoolType?
                .GetMethods(BindingFlags.Static | BindingFlags.Public)
                .SingleOrDefault(method => method.Name == "op_Implicit"
                                           && method.ReturnType == floatOrBoolType
                                           && method.GetParameters().Length == 1
                                           && method.GetParameters()[0].ParameterType == typeof(float));
            MathEquals = ReflectionUtils.FindUniqueMethod(ReflectionUtils.FindType("VF.Utils.BlendtreeMath"), "Equals",
                method => method.IsStatic && method.GetParameters().Length == 4
                          && method.GetParameters()[0].ParameterType == vfaParamType
                          && method.GetParameters()[1].ParameterType == typeof(float)
                          && method.ReturnType == conditionType);
            FloatBoolCreate = Prop(conditionType, "create", AllFlags);

            Smooth = Method(ReflectionUtils.FindType("VF.Service.SmoothingService"), "Smooth", 7);
            var globals = ReflectionUtils.FindType("VF.Feature.FullControllerBuilder")?
                .GetField("VRChatGlobalParams", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?
                .GetValue(null) as IEnumerable;
            if (globals != null) VrchatGlobalParams = new HashSet<string>(globals.OfType<string>());
        }

        private static MethodInfo Method(Type type, string name, int parameterCount) =>
            ReflectionUtils.FindUniqueMethod(type, name, method => method.GetParameters().Length == parameterCount);

        private static MethodInfo StaticMethod(Type type, string name, int parameterCount) =>
            ReflectionUtils.FindUniqueMethod(type, name,
                method => method.IsStatic && method.GetParameters().Length == parameterCount);

        private static PropertyInfo Prop(Type type, string name, BindingFlags flags = InstanceFlags) =>
            type?.GetProperty(name, flags);

        /** The layer graph every layer-rewriting pass walks; call from Install(). */
        internal static void DemandLayerGraph() {
            EnsureResolved();
            ReflectionUtils.Demand(LayerType, "VF.Utils.Controller.VFLayer");
            ReflectionUtils.Demand(GetFx, "ControllersService.GetFx()");
            ReflectionUtils.Demand(GetLayers, "VFController.GetLayers()");
            ReflectionUtils.Demand(GetDefaultLayer, "FixWriteDefaultsService.GetDefaultLayer()");
            ReflectionUtils.Demand(GetBindingsAnimatedInLayer,
                "LayerToTreeService.GetBindingsAnimatedInLayer(VFLayer)");
            ReflectionUtils.Demand(IsLayerTargeted, "AnimatorLayerControlOffsetService.IsLayerTargeted(VFLayer)");
            ReflectionUtils.Demand(LayerRemove, "VFLayer.Remove()");
            ReflectionUtils.Demand(LayerWeight, "VFLayer.weight");
            ReflectionUtils.Demand(LayerName, "VFLayer.name");
            ReflectionUtils.Demand(LayerMask, "VFLayer.mask");
            ReflectionUtils.Demand(LayerBlendingMode, "VFLayer.blendingMode");
            ReflectionUtils.Demand(LayerStateMachine, "VFLayer.stateMachine");
            ReflectionUtils.Demand(LayerHasSubMachines, "VFLayer.hasSubMachines");
            ReflectionUtils.Demand(SmStates, "VFStateMachine.states");
            ReflectionUtils.Demand(SmDefaultState, "VFStateMachine.defaultState");
            ReflectionUtils.Demand(SmEntryTransitions, "VFStateMachine.entryTransitions");
            ReflectionUtils.Demand(SmAnyStateTransitions, "VFStateMachine.anyStateTransitions");
            ReflectionUtils.Demand(SmBehaviours, "VFStateMachine.behaviours");
            ReflectionUtils.Demand(StateMotion, "VFState.motion");
            ReflectionUtils.Demand(StateTransitions, "VFState.transitions");
            ReflectionUtils.Demand(StateBehaviours, "VFState.behaviours");
            DemandStatePlayback();
        }

        /** Everything the toggle→blendtree conversions use; call from Install(). */
        internal static void DemandCore() {
            DemandLayerGraph();
            ReflectionUtils.Demand(NewLayer, "VFAvatarController.NewLayer(string, int)");
            ReflectionUtils.Demand(NewState, "VFLayer.NewState(string)");
            ReflectionUtils.Demand(StateWithAnimation, "VFState.WithAnimation(VFMotion)");
            ReflectionUtils.Demand(LayerGetId, "VFLayer.GetLayerId()");
            ReflectionUtils.Demand(TrConditions, "VFTransitionBase.conditions");
            ReflectionUtils.Demand(TrDestinationState, "VFTransitionBase.destinationState");
            ReflectionUtils.Demand(TrIsExit, "VFTransitionBase.isExit");
            ReflectionUtils.Demand(TrHasExitTime, "VFTransition.hasExitTime");
            ReflectionUtils.Demand(TrDuration, "VFTransition.duration");
            ReflectionUtils.Demand(TrHasFixedDuration, "VFTransition.hasFixedDuration");
            ReflectionUtils.Demand(MotionIsStatic, "VFMotion.IsStatic()");
            ReflectionUtils.Demand(MotionEvaluate, "VFMotion.EvaluateMotion(fraction)");
            ReflectionUtils.Demand(HasValidBinding, "ValidateBindingsService.HasValidBinding(VFMotion, VFGameObject)");
            ReflectionUtils.Demand(LayerAvatarObject, "LayerToTreeService.avatarObject");
            DemandParameterLookup();
            ReflectionUtils.Demand(ClipsFromMotion, "AnimatorIterator.Clips.From(VFMotion)");
            ReflectionUtils.Demand(clipCreate, "VFClip.Create(name)");
            ReflectionUtils.Demand(DirectCreate, "VFBlendTreeDirect.Create(string)");
            ReflectionUtils.Demand(DirectAddWeighted, "VFBlendTreeDirect.Add(string, VFMotion)");
            ReflectionUtils.Demand(DirectAddOne, "VFBlendTreeDirect.Add(VFMotion)");
            ReflectionUtils.Demand(Tree1DCreate, "VFBlendTree1D.Create(string, string)");
            ReflectionUtils.Demand(Tree1DAdd, "VFBlendTree1D.Add(float, VFMotion)");
            ReflectionUtils.Demand(TreeToMotionOp, "VFBlendTree op_Implicit(VFMotion)");
            ReflectionUtils.Demand(MathEquals, "BlendtreeMath.Equals(VFAParam, float, string, float)");
            ReflectionUtils.Demand(FloatBoolCreate, "BlendtreeMath.Condition.create");
            DemandDetachedParam();
            ReflectionUtils.Demand(VrchatGlobalParams, "FullControllerBuilder.VRChatGlobalParams");
        }

        /** VFController.TryGetParam + VFAParam.Save, behind FindParameter/ParametersOf. */
        internal static void DemandParameterLookup() {
            EnsureResolved();
            ReflectionUtils.Demand(ControllerTryGetParam, "VFController.TryGetParam(string, out VFAParam)");
            ReflectionUtils.Demand(ControllerParameters, "VFController.parameters (VFAParam[])");
            ReflectionUtils.Demand(ParamSave, "VFAParam.Save()");
        }

        /** The members MakeVfaFloat and ParamName need. */
        internal static void DemandDetachedParam() {
            EnsureResolved();
            ReflectionUtils.Demand(VfaParamCtor, "VFAParam(string, AnimatorControllerParameterType)");
            ReflectionUtils.Demand(VfaSetDefault, "VFAParam.SetDefault(FloatOrBool)");
            ReflectionUtils.Demand(FloatOrBoolFromFloat, "FloatOrBool.op_Implicit(float)");
            ReflectionUtils.Demand(VfaParamName, "VFAParam.name");
        }

        /** The VFState playback settings a converted state must leave at their defaults. */
        internal static void DemandStatePlayback() {
            ReflectionUtils.Demand(StateSpeed, "VFState.speed");
            ReflectionUtils.Demand(StateMirror, "VFState.mirror");
            ReflectionUtils.Demand(StateMirrorParamActive, "VFState.mirrorParameterActive");
            ReflectionUtils.Demand(StateCycleOffset, "VFState.cycleOffset");
            ReflectionUtils.Demand(StateCycleOffsetParamActive, "VFState.cycleOffsetParameterActive");
            ReflectionUtils.Demand(StateTimeParamActive, "VFState.timeParameterActive");
            ReflectionUtils.Demand(StateSpeedParamActive, "VFState.speedParameterActive");
        }

        /** The parameter as Unity would save it (a fresh copy), or null when it is not declared. */
        internal static UnityEngine.AnimatorControllerParameter FindParameter(object controller, string name) {
            if (name == null) return null;
            var args = new object[] { name, null };
            if (!(bool)ReflectionUtils.InvokeUnwrapped(ControllerTryGetParam, controller, args)) return null;
            return (UnityEngine.AnimatorControllerParameter)ReflectionUtils.InvokeUnwrapped(ParamSave, args[1], null);
        }

        /** Every declared parameter as Unity would save it (fresh copies). */
        internal static UnityEngine.AnimatorControllerParameter[] ParametersOf(object controller) =>
            ((IEnumerable)ControllerParameters.GetValue(controller))
            .Cast<object>()
            .Select(parameter => (UnityEngine.AnimatorControllerParameter)
                ReflectionUtils.InvokeUnwrapped(ParamSave, parameter, null))
            .ToArray();

        internal static string ParamName(object vfaParam) => (string)VfaParamName.GetValue(vfaParam);

        internal static object FloatOrBool(float value) => FloatOrBoolFromFloat.Invoke(null, new object[] { value });

        /** An empty in-memory clip. */
        internal static object NewEmptyClip(string name) => clipCreate.Invoke(null, new object[] { name });

        internal static object NewClipsIterator() => Activator.CreateInstance(ClipsIteratorType);

        internal static object NewTransition() => Activator.CreateInstance(TransitionType, nonPublic: true);

        internal static object NewTreeChild() => Activator.CreateInstance(TreeChildType);

        internal static MethodInfo CloseBehavioursAdd(Type behaviourType) =>
            BehavioursAdd.MakeGenericMethod(behaviourType);

        internal static MethodInfo CloseBehavioursGet(Type behaviourType) =>
            BehavioursGet.MakeGenericMethod(behaviourType);

        internal static object TreeToMotion(object vfBlendTree) => TreeToMotionOp.Invoke(null, new[] { vfBlendTree });

        internal static object GetBindingRoot(object layerToTreeService) =>
            LayerAvatarObject.GetValue(layerToTreeService);

        /**
         * A float VFAParam joined to no controller, standing in for VRCFury's old
         * `new VFAFloat(name, def)`. BlendtreeMath and SmoothingService read only its name and default.
         */
        internal static object MakeVfaFloat(string name, float def) {
            var parameter = VfaParamCtor.Invoke(new object[] {
                name, UnityEngine.AnimatorControllerParameterType.Float
            });
            ReflectionUtils.InvokeUnwrapped(VfaSetDefault, parameter, new[] { FloatOrBool(def) });
            return parameter;
        }

        /** BlendtreeMath.Equals(param, threshold).create(whenTrue, whenFalse) */
        internal static object EqualsSelect(string param, float threshold, object whenTrue, object whenFalse) {
            var condition = MathEquals.Invoke(null, new[] {
                MakeVfaFloat(param, 0f), (object)threshold, null, (object)0f
            });
            return ((Delegate)FloatBoolCreate.GetValue(condition)).DynamicInvoke(whenTrue, whenFalse);
        }

        /**
         * DbtLayerService.Create: a new end-of-stack layer holding one direct tree. The service is
         * [VFPrototypeScope] (it names the layer after its requester), so it is mirrored here.
         */
        internal static object CreateDbtLayer(object fx, string name) {
            var layer = ReflectionUtils.InvokeUnwrapped(NewLayer, fx, new object[] { name, -1 });
            var tree = DirectCreate.Invoke(null, new object[] { "DBT" });
            var state = ReflectionUtils.InvokeUnwrapped(NewState, layer, new object[] { "DBT" });
            ReflectionUtils.InvokeUnwrapped(StateWithAnimation, state, new[] { TreeToMotion(tree) });
            return tree;
        }
    }
}
