using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * VRCFury's clip/curve surface (VFClip, VFBinding, FloatOrObjectCurve) for the clip-facing
     * modules. Members stay null when unresolved; consumers Demand what they use from Install().
     * VFBinding is a struct travelling boxed as object; it overrides Equals and GetHashCode, so
     * it is safe as a dictionary or set key.
     */
    internal static class ClipCurveCompat {
        private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static bool resolved;

        internal static MethodInfo GetAllUsedControllers, ControllerGetClips, ControllerGetLayers;

        internal static Type ClipType;
        internal static MethodInfo ClipGetAllCurves, ClipGetAllBindings, ClipSetCurves, ClipIsProxyClip,
            ClipGetUseOriginalUserClip, ClipGetSourceAsset, ClipGetLengthInSeconds, ClipIsLooping,
            ClipGetAdditiveRefPose, ClipSave;
        internal static FieldInfo ClipFrameRate;
        internal static PropertyInfo SaveContextBindingRoot, SaveContextReuseSource;
        /** { null } when GetAllCurves takes its optional filter (VRCFury 1.1459.0+), else null. */
        private static object[] clipGetAllCurvesArgs;

        // (VFBinding, FloatOrObjectCurve) tuples, and the typed list SetCurves takes
        internal static Type CurveTupleType;
        internal static FieldInfo CurveTupleItem1, CurveTupleItem2;
        internal static PropertyInfo CurveIsFloat, CurveFloatCurve, CurveObjectCurve;
        private static Type curveListType;

        internal static Type BindingType;
        internal static PropertyInfo BindingPropertyName, BindingTarget;
        internal static MethodInfo BindingIsAnimatorBinding, BindingTryGetCurrentFloat, BindingNormalize,
            BindingGetDebugPath, BindingToEditorCurveBinding;

        /** VFGameObject's implicit conversion from GameObject; its constructor is private. */
        internal static MethodInfo WrapGameObjectOp;

        internal static void EnsureResolved() {
            if (resolved) return;
            resolved = true;

            GetAllUsedControllers = Method(
                ReflectionUtils.FindType("VF.Service.ControllersService"), "GetAllUsedControllers", 0);
            var controllerType = ReflectionUtils.FindType("VF.Utils.Controller.VFController");
            ControllerGetClips = Method(controllerType, "GetClips", 1);
            ControllerGetLayers = Method(controllerType, "GetLayers", 0);

            ClipType = ReflectionUtils.FindType("VF.Utils.Controller.VFClip");
            ClipGetAllCurves = ReflectionUtils.FindUniqueMethod(ClipType, "GetAllCurves", method => {
                var parameters = method.GetParameters();
                return parameters.Length == 0
                       || (parameters.Length == 1 && parameters[0].IsOptional
                           && !parameters[0].ParameterType.IsValueType);
            });
            clipGetAllCurvesArgs = ClipGetAllCurves?.GetParameters().Length == 1 ? new object[] { null } : null;
            ClipGetAllBindings = Method(ClipType, "GetAllBindings", 0);
            ClipSetCurves = Method(ClipType, "SetCurves", 1);
            ClipIsProxyClip = Method(ClipType, "IsProxyClip", 0);
            ClipGetUseOriginalUserClip = Method(ClipType, "GetUseOriginalUserClip", 1);
            ClipGetSourceAsset = ReflectionUtils.FindUniqueMethod(ClipType, "GetSourceAsset", InstanceFlags,
                method => method.GetParameters().Length == 0);
            ClipGetLengthInSeconds = Method(ClipType, "GetLengthInSeconds", 0);
            ClipIsLooping = Method(ClipType, "IsLooping", 0);
            ClipGetAdditiveRefPose = Method(ClipType, "GetAdditiveReferencePoseClip", 0);
            ClipFrameRate = ClipType?.GetField("frameRate", InstanceFlags);

            var saveContextType = ReflectionUtils.FindType("VF.Utils.Controller.VFSaveContext");
            SaveContextBindingRoot = saveContextType?.GetProperty("BindingRoot", InstanceFlags);
            SaveContextReuseSource = saveContextType?.GetProperty("ReuseSourceAssets", InstanceFlags);
            ClipSave = ReflectionUtils.FindUniqueMethod(ClipType, "Save",
                method => method.GetParameters().Length == 1
                          && method.GetParameters()[0].ParameterType == saveContextType
                          && typeof(Motion).IsAssignableFrom(method.ReturnType));

            CurveTupleType = ClipGetAllCurves?.ReturnType.GetElementType();
            CurveTupleItem1 = CurveTupleType?.GetField("Item1");
            CurveTupleItem2 = CurveTupleType?.GetField("Item2");
            curveListType = CurveTupleType == null ? null : typeof(List<>).MakeGenericType(CurveTupleType);
            var curveType = ReflectionUtils.FindType("VF.Utils.FloatOrObjectCurve");
            CurveIsFloat = curveType?.GetProperty("IsFloat");
            CurveFloatCurve = curveType?.GetProperty("FloatCurve");
            CurveObjectCurve = curveType?.GetProperty("ObjectCurve");

            BindingType = ReflectionUtils.FindType("VF.Utils.VFBinding");
            BindingPropertyName = BindingType?.GetProperty("propertyName", InstanceFlags);
            BindingTarget = BindingType?.GetProperty("target", InstanceFlags);
            BindingIsAnimatorBinding = ReflectionUtils.FindUniqueMethod(BindingType, "IsAnimatorBinding",
                method => !method.IsStatic && method.GetParameters().Length == 0);
            BindingTryGetCurrentFloat = Method(BindingType, "TryGetCurrentFloat", 2);
            BindingNormalize = Method(BindingType, "Normalize", 1);
            BindingGetDebugPath = Method(BindingType, "GetDebugPath", 1);
            BindingToEditorCurveBinding = ReflectionUtils.FindUniqueMethod(BindingType, "ToEditorCurveBinding",
                method => method.GetParameters().Length == 1 && method.ReturnType == typeof(EditorCurveBinding));

            VfGameObjectCompat.EnsureResolved();
            var vfGameObjectType = VfGameObjectCompat.VfGameObjectType;
            WrapGameObjectOp = ReflectionUtils.FindUniqueMethod(vfGameObjectType, "op_Implicit",
                method => method.IsStatic
                          && method.ReturnType == vfGameObjectType
                          && method.GetParameters().Length == 1
                          && method.GetParameters()[0].ParameterType == typeof(GameObject));
        }

        private static MethodInfo Method(Type type, string name, int parameterCount) =>
            ReflectionUtils.FindUniqueMethod(type, name, method => method.GetParameters().Length == parameterCount);

        /** The surface every clip-walking consumer shares; call from Install(). */
        internal static void DemandCore() {
            EnsureResolved();
            ReflectionUtils.Demand(GetAllUsedControllers, "ControllersService.GetAllUsedControllers()");
            ReflectionUtils.Demand(ControllerGetClips, "VFController.GetClips(layers)");
            ReflectionUtils.Demand(ClipType, "VF.Utils.Controller.VFClip");
            ReflectionUtils.Demand(ClipGetAllCurves, "VFClip.GetAllCurves()");
            ReflectionUtils.Demand(ClipIsProxyClip, "VFClip.IsProxyClip()");
            ReflectionUtils.Demand(CurveTupleType, "(VFBinding, FloatOrObjectCurve)");
            ReflectionUtils.Demand(CurveTupleItem1, "curve tuple Item1");
            ReflectionUtils.Demand(CurveTupleItem2, "curve tuple Item2");
            ReflectionUtils.Demand(CurveIsFloat, "FloatOrObjectCurve.IsFloat");
            ReflectionUtils.Demand(CurveFloatCurve, "FloatOrObjectCurve.FloatCurve");
            ReflectionUtils.Demand(BindingType, "VF.Utils.VFBinding");
            ReflectionUtils.Demand(BindingPropertyName, "VFBinding.propertyName");
            ReflectionUtils.Demand(BindingIsAnimatorBinding, "VFBinding.IsAnimatorBinding()");
            ReflectionUtils.Demand(WrapGameObjectOp, "VFGameObject op_Implicit(GameObject)");
        }

        // ---- curve tuples ----

        /** The entry's boxed VFBinding. */
        internal static object TupleBinding(object entry) => CurveTupleItem1.GetValue(entry);

        internal static object TupleCurve(object entry) => CurveTupleItem2.GetValue(entry);

        internal static bool IsFloat(object curve) => (bool)CurveIsFloat.GetValue(curve);

        internal static AnimationCurve FloatCurveOf(object curve) => CurveFloatCurve.GetValue(curve) as AnimationCurve;

        internal static ObjectReferenceKeyframe[] ObjectCurveOf(object curve) =>
            CurveObjectCurve.GetValue(curve) as ObjectReferenceKeyframe[];

        // ---- VFBinding ----

        internal static string PropertyNameOf(object binding) => BindingPropertyName.GetValue(binding) as string;

        /** The boxed VFGameObject the binding resolves to (null when unresolved); a valid dictionary key. */
        internal static object TargetOf(object binding) => BindingTarget?.GetValue(binding);

        /**
         * Animator-stream bindings (AAPs, humanoid muscles): parameters rather than scene
         * properties. VRCFury's own test, which correctly excludes an Animator's m_Enabled.
         */
        internal static bool IsAnimatorBinding(object binding) => (bool)BindingIsAnimatorBinding.Invoke(binding, null);

        /**
         * The avatar's resting value for the binding. VRCFury suppresses material property
         * drawers around the lookup, which makes it much faster than AnimationUtility here.
         */
        internal static bool TryGetRestValue(object binding, object vfAvatarRoot, out float value) {
            var args = new[] { vfAvatarRoot, null };
            var found = (bool)BindingTryGetCurrentFloat.Invoke(binding, args);
            value = found && args[1] is float f ? f : 0f;
            return found;
        }

        /** The normal form VRCFury indexes each layer's bindings under. */
        internal static object Normalize(object binding, bool combineRotation) =>
            BindingNormalize.Invoke(binding, new object[] { combineRotation });

        internal static string DebugPathOf(object binding) {
            if (BindingGetDebugPath == null) return "";
            try {
                return BindingGetDebugPath.Invoke(binding, new object[] { null }) as string ?? "";
            } catch {
                return "";
            }
        }

        /** The binding as it is written into the saved AnimationClip. */
        internal static EditorCurveBinding ToEditorCurveBinding(object binding, object vfRoot) =>
            (EditorCurveBinding)BindingToEditorCurveBinding.Invoke(binding, new[] { vfRoot });

        internal static object WrapGameObject(GameObject gameObject) =>
            gameObject == null || WrapGameObjectOp == null
                ? null
                : WrapGameObjectOp.Invoke(null, new object[] { gameObject });

        // ---- VFClip ----

        internal static Array AllCurvesOf(object clip) => (Array)ClipGetAllCurves.Invoke(clip, clipGetAllCurvesArgs);

        internal static Array AllBindingsOf(object clip) => (Array)ClipGetAllBindings.Invoke(clip, null);

        internal static bool IsProxyClip(object clip) => (bool)ClipIsProxyClip.Invoke(clip, null);

        internal static object GetUseOriginalUserClip(object clip, object vfBindingRoot) =>
            ClipGetUseOriginalUserClip.Invoke(clip, new[] { vfBindingRoot });

        /** A typed List<(VFBinding, FloatOrObjectCurve)> for SetCurves; a null curve removes that binding. */
        internal static object NewCurveBatch() => Activator.CreateInstance(curveListType);

        internal static void AddToBatch(object batch, object binding, object curve) =>
            ((IList)batch).Add(Activator.CreateInstance(CurveTupleType, binding, curve));

        internal static void SetCurves(object clip, object batch) => ClipSetCurves.Invoke(clip, new[] { batch });

        /** Every clip reachable from a VFController wrapper. */
        internal static IEnumerable ClipsFrom(object vfController) =>
            (IEnumerable)ControllerGetClips.Invoke(vfController, new object[] { null });

        /** Every used controller of the build, as VFController wrappers. */
        internal static IEnumerable<object> UsedControllers(object controllersService) =>
            ((IEnumerable)GetAllUsedControllers.Invoke(controllersService, null)).Cast<object>();
    }
}
