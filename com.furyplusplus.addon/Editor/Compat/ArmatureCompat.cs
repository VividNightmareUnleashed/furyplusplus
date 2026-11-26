using System;
using System.Reflection;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * VRCFury members shared by the Armature Link speed patches, resolved once per domain so
     * patches that prefix a method and patches that invoke it agree on the same MethodInfo.
     */
    internal static class ArmatureCompat {
        internal static MethodInfo ArmatureLinkApply { get; private set; }
        internal static FieldInfo ArmatureLinkAvatarField { get; private set; }
        internal static MethodInfo HapticSocketsApply { get; private set; }
        internal static FieldInfo HapticSocketsAvatarField { get; private set; }
        internal static MethodInfo GetConstraintsMethod { get; private set; }
        internal static MethodInfo RemoveFromPhysbones { get; private set; }
        internal static Type ConstraintType { get; private set; }
        internal static MethodInfo ConstraintCreate { get; private set; }
        internal static MethodInfo ConstraintGetAffectedObject { get; private set; }
        internal static MethodInfo ConstraintGetComponent { get; private set; }
        internal static MethodInfo ConstraintDestroy { get; private set; }
        internal static Type PhysboneType { get; private set; }
        internal static FieldInfo PhysboneIgnoreTransforms { get; private set; }
        internal static MethodInfo PhysboneGetRootTransform { get; private set; }
        internal static MethodInfo VfDestroy { get; private set; }
        internal static MethodInfo VfGetUploadRoots { get; private set; }
        internal static MethodInfo RewriteSkins { get; private set; }
        internal static MethodInfo GetRootName { get; private set; }
        internal static MethodInfo GetUsageReasons { get; private set; }
        internal static MethodInfo GetMutableMesh { get; private set; }
        internal static MethodInfo Dirty { get; private set; }
        /** The dynamics VFGameObject.Destroy prunes, in its order; GetRootTransform is null when unresolved. */
        internal static (Type ComponentType, MethodInfo GetRootTransform)[] DestroyCategories { get; private set; }

        private static bool resolved;

        internal static void EnsureResolved() {
            if (resolved) return;
            resolved = true;
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags nonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
            const BindingFlags statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

            var armatureType = ReflectionUtils.FindType("VF.Service.ArmatureLinkService");
            ArmatureLinkApply = ReflectionUtils.FindNoArgVoid(armatureType, "Apply");
            ArmatureLinkAvatarField = armatureType?.GetField("avatarObject", nonPublic);
            RewriteSkins = ReflectionUtils.FindUniqueMethod(armatureType, "RewriteSkins",
                method => method.ReturnType == typeof(void) && method.GetParameters().Length == 3);
            GetRootName = ReflectionUtils.FindUniqueMethod(armatureType, "GetRootName",
                method => method.ReturnType == typeof(string) && method.GetParameters().Length == 2);
            GetUsageReasons = ReflectionUtils.FindUniqueMethod(armatureType, "GetUsageReasons",
                method => method.IsStatic && method.GetParameters().Length == 1
                    && method.GetParameters()[0].ParameterType.FullName == "VF.Utils.VFGameObject");
            GetMutableMesh = ReflectionUtils.FindMethodWithLeadingSignature(
                ReflectionUtils.FindType("VF.Utils.RendererExtensions"),
                "GetMutableMesh", typeof(Mesh), typeof(Renderer), typeof(string));
            Dirty = ReflectionUtils.FindMethodWithSignature(
                ReflectionUtils.FindType("VF.Utils.DirtyUtils"), "Dirty", typeof(void), typeof(UnityEngine.Object));

            var hapticType = ReflectionUtils.FindType("VF.Service.BakeHapticSocketsService");
            HapticSocketsApply = ReflectionUtils.FindNoArgVoid(hapticType, "Apply");
            HapticSocketsAvatarField = hapticType?.GetField("avatarObject", nonPublic);

            VfGameObjectCompat.EnsureResolved();
            var vfGameObjectType = VfGameObjectCompat.VfGameObjectType;
            GetConstraintsMethod = ReflectionUtils.FindUniqueMethod(vfGameObjectType, "GetConstraints", method => {
                var parameters = method.GetParameters();
                return method.ReturnType.IsArray && parameters.Length == 2
                       && parameters[0].ParameterType == typeof(bool) && parameters[1].ParameterType == typeof(bool);
            });
            VfDestroy = ReflectionUtils.FindNoArgVoid(vfGameObjectType, "Destroy");
            VfGetUploadRoots = vfGameObjectType?.GetProperty("uploadRoots", any)?.GetGetMethod(true);

            RemoveFromPhysbones = ReflectionUtils.FindUniqueMethod(
                ReflectionUtils.FindType("VF.Utils.PhysboneUtils"), "RemoveFromPhysbones", method => {
                    var parameters = method.GetParameters();
                    return method.ReturnType == typeof(void) && parameters.Length == 2
                           && parameters[1].ParameterType == typeof(bool);
                });

            ConstraintType = ReflectionUtils.FindType("VF.Utils.VFConstraint");
            ConstraintCreate =
                ConstraintType?.GetMethod("CreateOrNull", statics, null, new[] { typeof(Component) }, null);
            ConstraintGetAffectedObject = ReflectionUtils.FindUniqueMethod(
                ConstraintType, "GetAffectedObject", method => method.GetParameters().Length == 0);
            ConstraintGetComponent = ReflectionUtils.FindUniqueMethod(
                ConstraintType, "GetComponent", method => method.GetParameters().Length == 0);
            ConstraintDestroy = ReflectionUtils.FindNoArgVoid(ConstraintType, "Destroy");

            PhysboneType = ReflectionUtils.FindType("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            var physboneBaseType = ReflectionUtils.FindType("VRC.Dynamics.VRCPhysBoneBase");
            PhysboneIgnoreTransforms = physboneBaseType?.GetField("ignoreTransforms", any);
            PhysboneGetRootTransform =
                physboneBaseType?.GetMethod("GetRootTransform", any, null, Type.EmptyTypes, null);

            DestroyCategories = new[] {
                ResolveDestroyCategory("VRC.Dynamics.VRCPhysBoneBase"),
                ResolveDestroyCategory("VRC.Dynamics.VRCPhysBoneColliderBase"),
                ResolveDestroyCategory("VRC.Dynamics.ContactBase")
            };
        }

        private static (Type, MethodInfo) ResolveDestroyCategory(string typeName) {
            var componentType = ReflectionUtils.FindType(typeName);
            if (componentType == null || !typeof(Component).IsAssignableFrom(componentType)) return default;
            return (componentType,
                ReflectionUtils.FindMethodWithSignature(componentType, "GetRootTransform", typeof(Transform)));
        }

        internal static void DemandArmatureLink() {
            EnsureResolved();
            ReflectionUtils.Demand(ArmatureLinkApply, "ArmatureLinkService.Apply()");
            ReflectionUtils.Demand(ArmatureLinkAvatarField, "ArmatureLinkService.avatarObject");
            VfGameObjectCompat.DemandCore();
        }

        internal static void DemandHapticSockets() {
            EnsureResolved();
            ReflectionUtils.Demand(HapticSocketsApply, "BakeHapticSocketsService.Apply()");
            ReflectionUtils.Demand(HapticSocketsAvatarField, "BakeHapticSocketsService.avatarObject");
            VfGameObjectCompat.DemandCore();
        }

        /**
         * Phase-boundary prefix body of the armature index patches: builds the per-phase context
         * from the service's avatar, or returns null (stock VRCFury) when the module is off, the
         * avatar is missing or building fails.
         */
        internal static T BeginPhase<T>(Module module, object service, FieldInfo avatarField, string name,
            Func<GameObject, T> build) where T : class {
            if (module?.Enabled != true) return null;
            try {
                var avatar = VfGameObjectCompat.Unwrap(avatarField.GetValue(service));
                return avatar == null ? null : build(avatar);
            } catch (Exception e) {
                Log.Warn(name + " fell back to VRCFury: " + e.Message);
                return null;
            }
        }
    }
}
