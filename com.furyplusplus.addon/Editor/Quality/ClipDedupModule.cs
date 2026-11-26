using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using UnityEditor;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * Controller-wide dedup of VRCFury-generated clips. VFSaveContext memoizes clips by object
     * identity, so content-equal VFClips would each become an asset; inside VFClip.Save the
     * first clip of a content key saves normally and every later one returns that asset.
     * Only generated or changed clips take part (one that can still alias its user asset is left
     * alone), never proxies. The key covers everything Save writes except the name, so the first
     * clip in save order names the shared asset. Scope is one save context: one controller and
     * the one asset file a shared clip could live in.
     */
    internal sealed class ClipDedupModule : Module<ClipDedupModule> {
        internal override string Id => "clipDedup";
        internal override string DisplayName => "Deduplicate generated clips (controller-wide)";
        internal override ModuleKind Kind => ModuleKind.Quality;
        internal override string SettingsGroup => "Animation clips";
        internal override string Description =>
            "Saves identical VRCFury-generated animation clips as one shared asset instead " +
            "of one per layer or blendtree slot.";

        internal override void Install(Harmony harmony, VrcfuryCompat compat) => ClipDedupPass.Install(harmony);

        internal override string ReportStats() => ClipDedupPass.LastStats;
        internal override void ResetStats() { ClipDedupPass.LastStats = null; ClipDedupPass.LastDuplicates = 0; }

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) =>
            ClipDedupPass.LastDuplicates > 0
                ? ($"{ClipDedupPass.LastDuplicates} duplicate clips removed last bake", ClipDedupPass.LastStats)
                : ((string, string)?)null;
    }

    internal static class ClipDedupPass {
        internal static string LastStats;
        internal static int LastDuplicates;

        // Per save context; contexts never interleave (Save is a depth-first walk). A null
        // canonical table means the module is off for the current context.
        [ThreadStatic] private static object activeContext;
        [ThreadStatic] private static Dictionary<string, Motion> canonicalByHash;
        [ThreadStatic] private static Dictionary<object, string> pendingHash;
        [ThreadStatic] private static Dictionary<object, int> additiveIds;
        [ThreadStatic] private static int duplicates;

        private sealed class ReferenceComparer : IEqualityComparer<object> {
            internal static readonly ReferenceComparer Instance = new ReferenceComparer();
            public new bool Equals(object left, object right) => ReferenceEquals(left, right);
            public int GetHashCode(object value) => RuntimeHelpers.GetHashCode(value);
        }

        internal static void Install(Harmony harmony) {
            ClipCurveCompat.DemandCore();
            ReflectionUtils.Demand(ClipCurveCompat.ClipGetUseOriginalUserClip, "VFClip.GetUseOriginalUserClip(root)");
            ReflectionUtils.Demand(ClipCurveCompat.ClipGetSourceAsset, "VFMotion.GetSourceAsset()");
            ReflectionUtils.Demand(ClipCurveCompat.ClipGetLengthInSeconds, "VFClip.GetLengthInSeconds()");
            ReflectionUtils.Demand(ClipCurveCompat.ClipIsLooping, "VFClip.IsLooping()");
            ReflectionUtils.Demand(ClipCurveCompat.ClipGetAdditiveRefPose, "VFClip.GetAdditiveReferencePoseClip()");
            ReflectionUtils.Demand(ClipCurveCompat.ClipFrameRate, "VFClip.frameRate");
            ReflectionUtils.Demand(ClipCurveCompat.BindingToEditorCurveBinding, "VFBinding.ToEditorCurveBinding(root)");
            ReflectionUtils.Demand(ClipCurveCompat.CurveObjectCurve, "FloatOrObjectCurve.ObjectCurve");
            var save = ReflectionUtils.Demand(ClipCurveCompat.ClipSave, "VFClip.Save(VFSaveContext)");
            ReflectionUtils.Demand(ClipCurveCompat.SaveContextBindingRoot, "VFSaveContext.BindingRoot");
            ReflectionUtils.Demand(ClipCurveCompat.SaveContextReuseSource, "VFSaveContext.ReuseSourceAssets");

            harmony.Patch(
                save,
                prefix: new HarmonyMethod(typeof(ClipDedupPass), nameof(SavePrefix)),
                postfix: new HarmonyMethod(typeof(ClipDedupPass), nameof(SavePostfix))
            );
        }

        /** False = a content-equal clip already saved; hand back its asset and skip the write. */
        private static bool SavePrefix(object __instance, object __0, ref Motion __result) {
            string hash;
            try {
                if (!ReferenceEquals(activeContext, __0)) {
                    activeContext = __0;
                    duplicates = 0;
                    var enabled = ClipDedupModule.Instance?.Enabled == true;
                    canonicalByHash = enabled ? new Dictionary<string, Motion>(StringComparer.Ordinal) : null;
                    pendingHash = enabled ? new Dictionary<object, string>() : null;
                    additiveIds = enabled ? new Dictionary<object, int>(ReferenceComparer.Instance) : null;
                }
                if (canonicalByHash == null || !IsEligible(__instance, __0)) return true;
                hash = HashClip(__instance, __0);
                if (hash == null) return true;
            } catch (Exception e) {
                Log.Warn("Clip dedup fell back to VRCFury: " + e.Message);
                return true;
            }

            if (canonicalByHash.TryGetValue(hash, out var canonical)) {
                __result = canonical;
                duplicates++;
                LastDuplicates = duplicates;
                LastStats = $"duplicates={duplicates}";
                return false;
            }
            pendingHash[__instance] = hash;
            return true;
        }

        private static void SavePostfix(object __instance, object __0, Motion __result) {
            if (pendingHash == null || __result == null || !ReferenceEquals(activeContext, __0)) return;
            if (!pendingHash.TryGetValue(__instance, out var hash)) return;
            pendingHash.Remove(__instance);
            canonicalByHash[hash] = __result;
        }

        /**
         * A clip that can still alias the user's own asset is off limits: Save hands back that
         * very asset, and merging two would drop one user clip's identity. Proxies are VRChat's.
         */
        private static bool IsEligible(object clip, object context) {
            if (ClipCurveCompat.IsProxyClip(clip)) return false;
            if (!(ClipCurveCompat.SaveContextReuseSource.GetValue(context) is bool reuse) || !reuse) return true;
            var bindingRoot = ClipCurveCompat.SaveContextBindingRoot.GetValue(context);
            return bindingRoot != null && ClipCurveCompat.GetUseOriginalUserClip(clip, bindingRoot) == null;
        }

        /** Null = the clip cannot be hashed faithfully; leave it out of the dedup. */
        private static string HashClip(object clip, object context) {
            var bindingRoot = ClipCurveCompat.SaveContextBindingRoot.GetValue(context);
            if (bindingRoot == null) return null;

            // Save clones the source asset (settings, events, bounds, wrap mode) or starts fresh.
            var builder = new StringBuilder();
            if (ClipCurveCompat.ClipGetSourceAsset.Invoke(clip, null) is AnimationClip source) {
                ClipContentKey.AppendClipFacts(builder, source);
            } else {
                builder.Append("clip|fresh").AppendLine();
            }

            // The in-memory state Save writes over that base.
            var frameRate = (float)ClipCurveCompat.ClipFrameRate.GetValue(clip);
            var looping = ClipCurveCompat.ClipIsLooping.Invoke(clip, null);
            var length = (float)ClipCurveCompat.ClipGetLengthInSeconds.Invoke(clip, null);
            builder.Append("rate|").Append(ClipContentKey.Float(frameRate)).Append('|')
                .Append(looping).Append('|')
                .Append(ClipContentKey.Float(length)).AppendLine();

            // The additive reference pose saves as its own asset, so only clips sharing it may merge.
            var additive = ClipCurveCompat.ClipGetAdditiveRefPose.Invoke(clip, null);
            if (additive != null && !additiveIds.ContainsKey(additive)) additiveIds[additive] = additiveIds.Count;
            builder.Append("additive|")
                .Append(additive == null ? "<null>" : additiveIds[additive].ToString()).AppendLine();

            var entries = new List<(EditorCurveBinding Binding, object Curve)>();
            foreach (var entry in ClipCurveCompat.AllCurvesOf(clip)) {
                var binding = ClipCurveCompat.TupleBinding(entry);
                entries.Add((ClipCurveCompat.ToEditorCurveBinding(binding, bindingRoot),
                    ClipCurveCompat.TupleCurve(entry)));
            }
            entries.Sort((a, b) => ClipContentKey.Compare(a.Binding, b.Binding));
            foreach (var (binding, curve) in entries) {
                if (!ClipContentKey.TryAppendCurve(builder, binding, curve)) return null;
            }
            return Hash128.Compute(builder.ToString()).ToString();
        }
    }
}
