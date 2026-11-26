using System;
using System.Reflection;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * NDMF's processed-avatar markers, fail-soft because NDMF is optional. A replayed avatar gets
     * both, so NDMF treats it like the output of a completed build: AlreadyProcessedTag with
     * processingCompleted (honored by NDMF's build hooks; VRCFury creates the same tag) and a
     * HookDedup entry with both phase flags (ApplyOnPlay checks it before calling
     * OnPreprocessAvatar at all). Without NDMF there is nothing to suppress.
     */
    internal static class NdmfCompat {
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private static bool resolved;
        private static bool warned;
        private static Type tagType;
        private static Type activatorType;
        private static FieldInfo processingCompleted;
        private static MethodInfo recordAvatar;
        private static FieldInfo ranEarlyHook;
        private static FieldInfo ranOptimization;

        internal static void EnsureResolved() {
            if (resolved) return;
            resolved = true;
            tagType = ReflectionUtils.FindType("nadena.dev.ndmf.runtime.AlreadyProcessedTag");
            activatorType = ReflectionUtils.FindType("nadena.dev.ndmf.runtime.AvatarActivator");
            processingCompleted = tagType?.GetField("processingCompleted", AnyInstance);
            recordAvatar = ReflectionUtils.FindType("nadena.dev.ndmf.HookDedup")?.GetMethod("RecordAvatar",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                null, new[] { typeof(GameObject) }, null);
            var stateType = recordAvatar?.ReturnType;
            ranEarlyHook = stateType?.GetField("ranEarlyHook", AnyInstance);
            ranOptimization = stateType?.GetField("ranOptimization", AnyInstance);
        }

        private static bool HasTag {
            get {
                EnsureResolved();
                return tagType != null && processingCompleted != null;
            }
        }

        /**
         * NDMF's per-avatar activation component. It destroys itself, and NDMF may be inside
         * GetOrAddComponent for it when a replay fires, so a restore must leave it alone.
         */
        internal static bool IsNdmfActivator(Component component) {
            EnsureResolved();
            return activatorType != null && activatorType.IsInstanceOfType(component);
        }

        internal static bool IsMarkedProcessed(GameObject avatar) {
            if (!HasTag) return false;
            try {
                var tag = avatar.GetComponent(tagType);
                return tag != null && processingCompleted.GetValue(tag) is true;
            } catch {
                return false;
            }
        }

        /** Mark a replayed avatar as fully NDMF-processed; warns once when NDMF's internals changed. */
        internal static void MarkProcessed(GameObject avatar) {
            if (!HasTag) return;
            try {
                var tag = avatar.GetComponent(tagType);
                if (tag == null) tag = avatar.AddComponent(tagType);
                tag.hideFlags = HideFlags.HideAndDontSave;
                processingCompleted.SetValue(tag, true);
                var state = recordAvatar?.Invoke(null, new object[] { avatar });
                if (state != null) {
                    ranEarlyHook?.SetValue(state, true);
                    ranOptimization?.SetValue(state, true);
                }
            } catch (Exception e) {
                if (warned) return;
                warned = true;
                Log.Warn("NDMF processed-marking unavailable; repeat preprocess calls fall "
                         + "back to VRCFury's own dedup: " + e.Message);
            }
        }
    }
}
