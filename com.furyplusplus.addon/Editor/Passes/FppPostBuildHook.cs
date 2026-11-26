using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace FuryPlusPlus {
    /**
     * Runs the whole-avatar parameter passes after VRCFury's main build (order -10000) and
     * before its parameter compressor (int.MaxValue-100): expression parameters are complete
     * but not yet compressed, so bits reclaimed here shrink the compressor's work.
     */
    internal class FppPostBuildHook : GuardedPreprocessorPass {
        public override int callbackOrder => 1_000_000;

        // The SDK chain may visit a root more than once within one editor tick; a
        // delayCall-cleared latch limits us to one pass per root per build.
        private static readonly HashSet<int> ProcessedThisTick = new HashSet<int>();
        private static bool clearScheduled;

        protected override bool Run(GameObject avatarObject) {
            var descriptor = avatarObject.GetComponent<VRCAvatarDescriptor>();
            if (descriptor == null) return true;
            if (!AvatarPipelineCompat.VrcfuryRanOn(avatarObject)) return true;

            if (!ProcessedThisTick.Add(avatarObject.GetInstanceID())) return true;
            if (!clearScheduled) {
                clearScheduled = true;
                EditorApplication.delayCall += () => {
                    ProcessedThisTick.Clear();
                    clearScheduled = false;
                };
            }

            var stripped = new List<string>();
            var narrowed = new List<string>();
            // Never touch a user asset: post-build the descriptor must reference VRCFury's copy.
            var paramsAsset = descriptor.expressionParameters;
            var assetPath = paramsAsset == null ? null : AssetDatabase.GetAssetPath(paramsAsset);
            if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Packages/com.vrcfury.temp")) {
                Log.Warn("Post-build parameter passes skipped: expression parameters are not a " +
                         "VRCFury-generated asset (" +
                         (string.IsNullOrEmpty(assetPath) ? "unsaved" : assetPath) + ").");
            } else {
                var index = ParamUsageIndex.Build(descriptor);
                if (ModuleRegistry.IsOn(StripUnusedParamsModule.Instance)) stripped = StripUnusedParamsPass.Run(descriptor, index);
                if (ModuleRegistry.IsOn(NarrowIntParamsModule.Instance)) narrowed = NarrowIntParamsPass.Run(descriptor, index);
            }
            // Runs even when the passes were skipped: the compressor settings still shape the layout.
            return CheckCrossPlatform(descriptor, stripped, narrowed);
        }

        /** Records desktop uploads; returns false to fail a mobile build that would desync. */
        private static bool CheckCrossPlatform(
            VRCAvatarDescriptor descriptor, List<string> stripped, List<string> narrowed) {
            var blueprintId = AvatarPipelineCompat.GetBlueprintId(descriptor);
            var target = EditorUserBuildSettings.activeBuildTarget;
            if (target == BuildTarget.Android || target == BuildTarget.iOS) {
                // Only relevant while VRCFury's own mobile parameter alignment is active.
                if (!EditorPrefs.GetBool("com.vrcfury.alignMobile", true)) return true;
                if (FppSidecar.VerifyMobileDecision(blueprintId, stripped, out var error, narrowed)) return true;
                Log.Error(error);
                return false;
            }
            // On gate failure assume not uploading, so no record is written for a build that may not ship.
            if (UploadCompat.IsActuallyUploading(assumeOnFailure: false)) {
                FppSidecar.SaveDesktopDecision(blueprintId, stripped, narrowed);
            }
            return true;
        }
    }
}
