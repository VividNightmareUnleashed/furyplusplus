using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * Replaces Armature Link's per-bone skin mutation with one chronological replay per skin.
     * Rewrites are recorded per call and committed before VRCFury reads skin state to name
     * linked roots or prune unused bones.
     */
    internal sealed class ArmatureSkinIndexModule : Module<ArmatureSkinIndexModule> {
        internal override string Id => "armatureSkinIndex";
        internal override string DisplayName => "Batch skin rewrites";
        internal override ModuleKind Kind => ModuleKind.Speed;
        internal override string SettingsGroup => "Armature & links";
        internal override string Description =>
            "Applies Armature Link's bone and bindpose rewrites once per mesh instead of once per " +
            "bone.";

        private sealed class Rewrite {
            internal Transform From;
            internal Transform To;
            internal Matrix4x4 BindposeDelta;
            /** The original RewriteSkins arguments, for handing the rewrite back to VRCFury. */
            internal object[] Args;
        }

        private sealed class Context {
            internal object Service;
            internal GameObject Avatar;
            internal readonly List<Rewrite> Rewrites = new List<Rewrite>();
        }

        [ThreadStatic] private static Context active;

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            ArmatureCompat.DemandArmatureLink();
            ReflectionUtils.Demand(ArmatureCompat.RewriteSkins, "ArmatureLinkService.RewriteSkins(...)");
            ReflectionUtils.Demand(ArmatureCompat.GetRootName, "ArmatureLinkService.GetRootName(...)");
            ReflectionUtils.Demand(ArmatureCompat.GetUsageReasons, "ArmatureLinkService.GetUsageReasons(...)");
            ReflectionUtils.Demand(ArmatureCompat.GetMutableMesh, "RendererExtensions.GetMutableMesh(...)");
            ReflectionUtils.Demand(ArmatureCompat.Dirty, "DirtyUtils.Dirty(Object)");

            harmony.Patch(ArmatureCompat.ArmatureLinkApply, prefix: Hook(nameof(Begin)), finalizer: Hook(nameof(End)));
            harmony.Patch(ArmatureCompat.RewriteSkins, prefix: Hook(nameof(RecordRewrite)));
            // Root naming and pruning must both see the latest bone references.
            harmony.Patch(ArmatureCompat.GetRootName, prefix: Hook(nameof(Flush)));
            harmony.Patch(ArmatureCompat.GetUsageReasons, prefix: Hook(nameof(Flush)));
        }

        private static void Begin(object __instance) {
            active = ArmatureCompat.BeginPhase(Instance, __instance, ArmatureCompat.ArmatureLinkAvatarField,
                "Batched skin rewrite", avatar => new Context { Service = __instance, Avatar = avatar });
        }

        private static Exception End(Exception __exception) {
            try {
                Flush(); // Rewrites recorded after the last GetRootName still have to land.
            } catch (Exception e) {
                // Only VRCFury's own RewriteSkins can throw here, and it would have thrown in a stock bake too.
                return __exception ?? e;
            } finally {
                active = null;
            }
            return __exception;
        }

        private static bool RecordRewrite(object __0, object __1, object __2) {
            var context = active;
            if (context == null) return true;

            var from = VfGameObjectCompat.Unwrap(__0)?.transform;
            var to = VfGameObjectCompat.Unwrap(__1)?.transform;
            if (from == null || to == null) return true;

            context.Rewrites.Add(new Rewrite {
                From = from,
                To = to,
                // Captured now: a later link can align a parent and move `from` before the commit.
                BindposeDelta = to.worldToLocalMatrix * from.localToWorldMatrix,
                Args = new[] { __0, __1, __2 },
            });
            return false;
        }

        /**
         * Commits the recorded rewrites. Clearing them is required for correctness: BindposeDelta
         * is applied multiplicatively, so replaying a committed rewrite would compound it.
         * If committing fails, the rewrites go back to VRCFury's own RewriteSkins and batching
         * stops for this run. Skins committed before the failure no longer hold the `from` bones,
         * so VRCFury leaves them alone.
         */
        private static void Flush() {
            var context = active;
            if (context == null || context.Avatar == null || context.Rewrites.Count == 0) return;

            try {
                foreach (var skin in context.Avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true)) {
                    RewriteSkin(skin, context.Rewrites);
                }
                context.Rewrites.Clear();
            } catch (Exception e) {
                active = null;
                Log.Warn("Batched skin rewrite fell back to VRCFury: " + e.Message);
                var target = ArmatureCompat.RewriteSkins.IsStatic ? null : context.Service;
                foreach (var rewrite in context.Rewrites) {
                    ReflectionUtils.InvokeUnwrapped(ArmatureCompat.RewriteSkins, target, rewrite.Args);
                }
                context.Rewrites.Clear();
            }
        }

        private static void RewriteSkin(SkinnedMeshRenderer skin, List<Rewrite> rewrites) {
            var bones = skin.bones;
            if (bones == null || bones.Length == 0) return;

            var slotsByBone = new Dictionary<Transform, List<int>>();
            for (var i = 0; i < bones.Length; i++) {
                if (bones[i] != null) slotsByBone.GetOrAddList(bones[i]).Add(i);
            }

            Mesh mesh = null;
            Matrix4x4[] bindposes = null;
            var changed = false;
            foreach (var rewrite in rewrites) {
                if (rewrite.From == null || rewrite.To == null) continue;
                if (!slotsByBone.TryGetValue(rewrite.From, out var slots)) continue;

                if (!changed) {
                    mesh = ReflectionUtils.InvokeUnwrapped(ArmatureCompat.GetMutableMesh, null,
                        ReflectionUtils.PadOptionalArgs(ArmatureCompat.GetMutableMesh, new object[] {
                            skin, "Needed to change bone bind-poses for Armature Link to re-use bones on base armature"
                        })) as Mesh;
                    bindposes = mesh?.bindposes;
                    changed = true;
                }

                foreach (var slot in slots) {
                    if (bindposes != null && slot < bindposes.Length) {
                        bindposes[slot] = rewrite.BindposeDelta * bindposes[slot];
                    }
                    bones[slot] = rewrite.To;
                }
                slotsByBone.Remove(rewrite.From);
                slotsByBone.GetOrAddList(rewrite.To).AddRange(slots);
            }
            if (!changed) return;

            if (bindposes != null) {
                // VRCFury's Enumerable.Zip truncates bindposes to the bone count; preserve that.
                Array.Resize(ref bindposes, Math.Min(bones.Length, bindposes.Length));
                mesh.bindposes = bindposes;
            }
            skin.bones = bones;
            ReflectionUtils.InvokeUnwrapped(ArmatureCompat.Dirty, null, new object[] { skin });
        }
    }
}
