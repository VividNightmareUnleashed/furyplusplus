using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * Snapshots the avatar's PhysBones by root once per phase. Stock RemoveFromPhysbones scans
     * the whole hierarchy for the same set on every wrapper creation and every move.
     */
    internal sealed class ArmaturePhysboneIndexModule : Module<ArmaturePhysboneIndexModule> {
        internal override string Id => "armaturePhysboneIndex";
        internal override string DisplayName => "Index PhysBones";
        internal override ModuleKind Kind => ModuleKind.Speed;
        internal override string SettingsGroup => "Armature & links";
        internal override string Description =>
            "Lists the avatar's PhysBones once per phase instead of re-scanning the hierarchy for " +
            "each move.";

        /** PhysBones keyed by the instance id of their root transform. */
        [ThreadStatic] private static Dictionary<int, List<Component>> active;

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            ArmatureCompat.DemandArmatureLink();
            ArmatureCompat.DemandHapticSockets();
            ReflectionUtils.Demand(ArmatureCompat.RemoveFromPhysbones, "PhysboneUtils.RemoveFromPhysbones(...)");
            ReflectionUtils.Demand(ArmatureCompat.PhysboneType, "VRCPhysBone");
            ReflectionUtils.Demand(ArmatureCompat.PhysboneIgnoreTransforms, "VRCPhysBoneBase.ignoreTransforms");
            ReflectionUtils.Demand(ArmatureCompat.PhysboneGetRootTransform, "VRCPhysBoneBase.GetRootTransform()");

            harmony.Patch(ArmatureCompat.ArmatureLinkApply, prefix: Hook(nameof(Begin)), finalizer: Hook(nameof(End)));
            harmony.Patch(ArmatureCompat.HapticSocketsApply,
                prefix: Hook(nameof(BeginHaptics)), finalizer: Hook(nameof(End)));
            harmony.Patch(ArmatureCompat.RemoveFromPhysbones, prefix: Hook(nameof(RemoveFromPhysbones)));
        }

        private static void Begin(object __instance) {
            active = BuildIndex(__instance, ArmatureCompat.ArmatureLinkAvatarField);
        }

        private static void BeginHaptics(object __instance) {
            active = BuildIndex(__instance, ArmatureCompat.HapticSocketsAvatarField);
        }

        private static Dictionary<int, List<Component>> BuildIndex(object service, FieldInfo avatarField) {
            return ArmatureCompat.BeginPhase(Instance, service, avatarField, "PhysBone index", avatar => {
                var byRoot = new Dictionary<int, List<Component>>();
                foreach (var component in avatar.GetComponentsInChildren(ArmatureCompat.PhysboneType, true)) {
                    var root = ArmatureCompat.PhysboneGetRootTransform.Invoke(component, null) as Transform;
                    if (root != null) byRoot.GetOrAddList(root.GetInstanceID()).Add(component);
                }
                return byRoot;
            });
        }

        private static Exception End(Exception __exception) {
            active = null;
            return __exception;
        }

        /** Handles only `force` calls (`__1`); the others first run VRCFury's usage check. */
        private static bool RemoveFromPhysbones(object __0, bool __1) {
            var byRoot = active;
            if (byRoot == null || !__1) return true;

            var gameObject = VfGameObjectCompat.Unwrap(__0);
            if (gameObject == null) return true;
            var transform = gameObject.transform;

            // Only PhysBones rooted on a strict ancestor can contain this object.
            for (var ancestor = transform.parent; ancestor != null; ancestor = ancestor.parent) {
                if (!byRoot.TryGetValue(ancestor.GetInstanceID(), out var physbones)) continue;
                foreach (var component in physbones) {
                    if (component == null) continue;
                    var ignoreTransforms = ArmatureCompat.PhysboneIgnoreTransforms.GetValue(component) as IList;
                    if (ignoreTransforms == null) return true;

                    var alreadyExcluded = false;
                    foreach (var item in ignoreTransforms) {
                        var ignored = item as Transform;
                        if (ignored != null && transform.IsChildOf(ignored)) {
                            alreadyExcluded = true;
                            break;
                        }
                    }
                    if (!alreadyExcluded) ignoreTransforms.Add(transform);
                }
            }
            return false;
        }
    }
}
