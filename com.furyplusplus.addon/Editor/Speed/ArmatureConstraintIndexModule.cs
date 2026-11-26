using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * Replaces Armature Link's whole-avatar constraint scans with one per-phase index. Entries
     * keep live Transform references so hierarchy moves keep parent/child queries correct, and
     * destroyed constraints are filtered at lookup time.
     */
    internal sealed class ArmatureConstraintIndexModule : Module<ArmatureConstraintIndexModule> {
        internal override string Id => "armatureConstraintIndex";
        internal override string DisplayName => "Index constraints";
        internal override ModuleKind Kind => ModuleKind.Speed;
        internal override string SettingsGroup => "Armature & links";
        internal override string Description =>
            "Builds one constraint index per phase instead of scanning the whole avatar thousands " +
            "of times.";

        private sealed class Entry {
            internal int Order;
            internal object Wrapper;
            internal Component Component;
            internal Transform Affected;
        }

        private sealed class Context {
            internal readonly List<Entry> Entries = new List<Entry>();
            internal readonly Dictionary<int, List<Entry>> ByAffected = new Dictionary<int, List<Entry>>();
        }

        [ThreadStatic] private static Context active;

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            ArmatureCompat.DemandArmatureLink();
            ArmatureCompat.DemandHapticSockets();
            ReflectionUtils.Demand(ArmatureCompat.GetConstraintsMethod, "VFGameObject.GetConstraints(...)");
            ReflectionUtils.Demand(ArmatureCompat.ConstraintType, "VF.Utils.VFConstraint");
            ReflectionUtils.Demand(ArmatureCompat.ConstraintCreate, "VFConstraint.CreateOrNull(Component)");
            ReflectionUtils.Demand(ArmatureCompat.ConstraintGetAffectedObject, "VFConstraint.GetAffectedObject()");
            ReflectionUtils.Demand(ArmatureCompat.ConstraintGetComponent, "VFConstraint.GetComponent()");

            harmony.Patch(ArmatureCompat.ArmatureLinkApply, prefix: Hook(nameof(Begin)), finalizer: Hook(nameof(End)));
            harmony.Patch(ArmatureCompat.HapticSocketsApply,
                prefix: Hook(nameof(BeginHaptics)), finalizer: Hook(nameof(End)));
            harmony.Patch(ArmatureCompat.GetConstraintsMethod, prefix: Hook(nameof(GetConstraints)));
        }

        private static void Begin(object __instance) {
            active = BuildIndex(__instance, ArmatureCompat.ArmatureLinkAvatarField);
        }

        private static void BeginHaptics(object __instance) {
            active = BuildIndex(__instance, ArmatureCompat.HapticSocketsAvatarField);
        }

        private static Context BuildIndex(object service, FieldInfo avatarField) {
            return ArmatureCompat.BeginPhase(Instance, service, avatarField, "Constraint index", avatar => {
                var context = new Context();
                foreach (var component in avatar.GetComponentsInChildren<Component>(true)) {
                    // Null is a missing script. CreateOrNull only wraps constraints, so skip the
                    // avatar's many Transforms without a reflection call.
                    if (component == null || component is Transform) continue;
                    var wrapper = ArmatureCompat.ConstraintCreate.Invoke(null, new object[] { component });
                    if (wrapper == null) continue;

                    var affectedWrapper = ArmatureCompat.ConstraintGetAffectedObject.Invoke(wrapper, null);
                    var affected = VfGameObjectCompat.Unwrap(affectedWrapper)?.transform;
                    var constraint = ArmatureCompat.ConstraintGetComponent.Invoke(wrapper, null) as Component;
                    if (affected == null || constraint == null) continue;

                    var entry = new Entry {
                        Order = context.Entries.Count, Wrapper = wrapper, Component = constraint, Affected = affected
                    };
                    context.Entries.Add(entry);
                    context.ByAffected.GetOrAddList(affected.GetInstanceID()).Add(entry);
                }
                return context;
            });
        }

        private static Exception End(Exception __exception) {
            active = null;
            return __exception;
        }

        /** `__0` is includeParents, `__1` includeChildren. */
        private static bool GetConstraints(object __instance, bool __0, bool __1, ref object __result) {
            var context = active;
            if (context == null) return true;

            var requestedObject = VfGameObjectCompat.Unwrap(__instance);
            if (requestedObject == null) return true;
            var requested = requestedObject.transform;

            var entries = new List<Entry>();
            if (__0) {
                for (var current = requested; current != null; current = current.parent) {
                    AddBucket(context, current, entries);
                }
            } else if (__1) {
                // A pruned subtree can hold thousands of transforms but the avatar few
                // constraints, so test the entries instead of scanning children.
                foreach (var entry in context.Entries) {
                    if (entry.Affected != null && entry.Affected.IsChildOf(requested)) entries.Add(entry);
                }
            } else {
                AddBucket(context, requested, entries);
            }

            // Return the stock component-scan order, not hierarchy order.
            entries.RemoveAll(entry => entry.Component == null || entry.Affected == null);
            entries.Sort((left, right) => left.Order.CompareTo(right.Order));

            var output = Array.CreateInstance(ArmatureCompat.ConstraintType, entries.Count);
            for (var i = 0; i < entries.Count; i++) output.SetValue(entries[i].Wrapper, i);
            __result = output;
            return false;
        }

        private static void AddBucket(Context context, Transform transform, List<Entry> output) {
            if (context.ByAffected.TryGetValue(transform.GetInstanceID(), out var bucket)) output.AddRange(bucket);
        }
    }
}
