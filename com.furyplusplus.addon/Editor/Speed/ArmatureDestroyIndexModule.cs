using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FuryPlusPlus {
    /**
     * VFGameObject.Destroy rediscovers every PhysBone, collider and contact in the upload roots
     * for each pruned Armature Link object. This snapshots those three ordered component lists at
     * the first prune and reuses them, keeping VRCFury's per-object filtering and destroy order.
     */
    internal sealed class ArmatureDestroyIndexModule : Module<ArmatureDestroyIndexModule> {
        internal override string Id => "armatureDestroyIndex";
        internal override string DisplayName => "Index dynamics for cleanup";
        internal override ModuleKind Kind => ModuleKind.Speed;
        internal override string SettingsGroup => "Armature & links";
        internal override string Description =>
            "Lists dynamics components once per phase instead of re-scanning for each removed " +
            "object.";

        private sealed class IndexedComponent {
            internal int Order;
            internal Component Component;
            internal GameObject UploadRoot;
        }

        private sealed class Context {
            internal GameObject Avatar;
            internal List<GameObject> UploadRoots;
            /** Per destroy category: components keyed by the instance id of their root transform. */
            internal List<Dictionary<int, List<IndexedComponent>>> CategoryIndexes;
        }

        [ThreadStatic] private static Context active;

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            ArmatureCompat.DemandArmatureLink();
            ReflectionUtils.Demand(ArmatureCompat.GetConstraintsMethod, "VFGameObject.GetConstraints(...)");
            ReflectionUtils.Demand(ArmatureCompat.ConstraintDestroy, "VFConstraint.Destroy()");
            ReflectionUtils.Demand(ArmatureCompat.VfDestroy, "VFGameObject.Destroy()");
            ReflectionUtils.Demand(ArmatureCompat.VfGetUploadRoots, "VFGameObject.uploadRoots");
            foreach (var category in ArmatureCompat.DestroyCategories) {
                ReflectionUtils.Demand(category.GetRootTransform, "VRC dynamics component GetRootTransform()");
            }

            harmony.Patch(ArmatureCompat.ArmatureLinkApply, prefix: Hook(nameof(Begin)), finalizer: Hook(nameof(End)));
            harmony.Patch(ArmatureCompat.VfDestroy, prefix: Hook(nameof(Destroy)));
        }

        private static void Begin(object __instance) {
            active = ArmatureCompat.BeginPhase(Instance, __instance, ArmatureCompat.ArmatureLinkAvatarField,
                "Destroy index", avatar => new Context { Avatar = avatar });
        }

        private static Exception End(Exception __exception) {
            active = null;
            return __exception;
        }

        private static bool Destroy(object __instance) {
            var context = active;
            if (context == null) return true;

            var targetObject = VfGameObjectCompat.Unwrap(__instance);
            if (targetObject == null || context.Avatar == null
                || !targetObject.transform.IsChildOf(context.Avatar.transform)) {
                return true;
            }

            try {
                if (!(ReflectionUtils.InvokeUnwrapped(ArmatureCompat.VfGetUploadRoots, __instance, null)
                        is IEnumerable roots)) return true;
                var uploadRoots = roots.Cast<object>().Select(VfGameObjectCompat.Unwrap).ToList();
                if (uploadRoots.Any(root => root == null)) return true;

                if (context.UploadRoots == null) {
                    BuildIndex(context, uploadRoots);
                } else if (!context.UploadRoots.SequenceEqual(uploadRoots)) {
                    return true; // A different upload-root set is outside the index's exactness boundary.
                }
            } catch (Exception e) {
                active = null;
                Log.Warn("Destroy index fell back to VRCFury: " + e.Message);
                return true;
            }

            // The destroyed subtree is the same for all three categories.
            var subtree = targetObject.transform.GetComponentsInChildren<Transform>(true);
            foreach (var categoryIndex in context.CategoryIndexes) {
                var matches = new List<IndexedComponent>();
                foreach (var child in subtree) {
                    if (categoryIndex.TryGetValue(child.GetInstanceID(), out var bucket)) matches.AddRange(bucket);
                }
                matches.Sort((left, right) => left.Order.CompareTo(right.Order));
                foreach (var entry in matches) {
                    // A fresh scan would no longer see destroyed components or ones that left their upload root.
                    var component = entry.Component;
                    if (component == null || entry.UploadRoot == null
                        || !component.transform.IsChildOf(entry.UploadRoot.transform)) continue;
                    Object.DestroyImmediate(component);
                }
            }

            var constraints = ReflectionUtils.InvokeUnwrapped(
                ArmatureCompat.GetConstraintsMethod, __instance, new object[] { false, true });
            foreach (var constraint in (IEnumerable)constraints) {
                ReflectionUtils.InvokeUnwrapped(ArmatureCompat.ConstraintDestroy, constraint, null);
            }

            Object.DestroyImmediate(targetObject);
            return false;
        }

        private static void BuildIndex(Context context, List<GameObject> uploadRoots) {
            context.CategoryIndexes = new List<Dictionary<int, List<IndexedComponent>>>();
            foreach (var (componentType, getRootTransform) in ArmatureCompat.DestroyCategories) {
                var byRoot = new Dictionary<int, List<IndexedComponent>>();
                var order = 0;
                foreach (var uploadRoot in uploadRoots) {
                    foreach (var component in uploadRoot.GetComponentsInChildren(componentType, true)) {
                        var root = ReflectionUtils.InvokeUnwrapped(getRootTransform, component, null) as Transform;
                        if (root == null) continue;
                        byRoot.GetOrAddList(root.GetInstanceID()).Add(new IndexedComponent {
                            Order = order++, Component = component, UploadRoot = uploadRoot
                        });
                    }
                }
                context.CategoryIndexes.Add(byRoot);
            }
            context.UploadRoots = uploadRoots;
        }
    }
}
