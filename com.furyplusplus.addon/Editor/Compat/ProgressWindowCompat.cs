using System;
using System.Reflection;
using UnityEditor;

namespace FuryPlusPlus {
    /** Reflected Unity/VRCFury progress-window entry points used by cosmetic patches. */
    internal static class ProgressWindowCompat {
        private static bool resolved;
        private static Type featureOrder;

        internal static MethodInfo Create { get; private set; }
        internal static MethodInfo Progress { get; private set; }
        internal static MethodInfo RepaintImmediately { get; private set; }
        /** FeatureBuilderAction.GetPriorty(): the action's FeatureOrder. Optional; null when missing. */
        internal static MethodInfo ActionGetPriority { get; private set; }

        internal static void EnsureResolved() {
            if (resolved) return;
            resolved = true;
            var windowType = ReflectionUtils.FindType("VF.VRCFProgressWindow");
            Create = ReflectionUtils.FindUniqueMethod(
                windowType, "Create",
                method => method.IsStatic && method.GetParameters().Length == 0);
            Progress = ReflectionUtils.FindMethodWithSignature(
                windowType, "Progress", typeof(void), typeof(float), typeof(string));
            RepaintImmediately = ReflectionUtils.FindNoArgVoid(
                typeof(EditorWindow), "RepaintImmediately");

            var actionType = ReflectionUtils.FindType("VF.Feature.Base.FeatureBuilderAction");
            bool IsPriorityGetter(MethodInfo method) =>
                !method.IsStatic && method.GetParameters().Length == 0 && method.ReturnType.IsEnum;
            // VRCFury spells it "GetPriorty"; accept the corrected spelling too.
            ActionGetPriority = ReflectionUtils.FindUniqueMethod(actionType, "GetPriorty", IsPriorityGetter)
                                ?? ReflectionUtils.FindUniqueMethod(actionType, "GetPriority", IsPriorityGetter);
            featureOrder = ActionGetPriority?.ReturnType;
        }

        /** The numeric value of a FeatureOrder member, or null when this VRCFury has no such member. */
        internal static int? FeatureOrderValue(string name) {
            if (featureOrder == null || !Enum.IsDefined(featureOrder, name)) return null;
            return Convert.ToInt32(Enum.Parse(featureOrder, name));
        }

        /** The FeatureOrder value of a FeatureBuilderAction, or null when it cannot be read. */
        internal static int? PriorityOf(object action) {
            if (ActionGetPriority == null || action == null) return null;
            var value = ActionGetPriority.Invoke(action, null);
            return value == null ? (int?)null : Convert.ToInt32(value);
        }
    }
}
