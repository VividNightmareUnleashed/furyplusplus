using System;
using HarmonyLib;

namespace FuryPlusPlus {
    /**
     * In non-upload builds Armature Link adds a VRCFuryDebugInfo to every merged bone: thousands
     * of diagnostic-only components on large outfits, carried through pruning, component scans and
     * NDMF cloning. This reports "uploading" to that one decision; runtime output is unchanged.
     */
    internal sealed class ArmatureDebugInfoModule : Module<ArmatureDebugInfoModule> {
        internal override string Id => "skipArmatureDebugInfo";
        internal override string DisplayName => "Skip bone debug info in play mode";
        internal override ModuleKind Kind => ModuleKind.Speed;
        internal override string SettingsGroup => "Armature & links";
        internal override string Description =>
            "Skips the VRCFuryDebugInfo components Armature Link adds to merged bones in play " +
            "mode. Uploads are unchanged.";

        [ThreadStatic] private static bool suppress;

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            UploadCompat.DemandCore();
            ArmatureCompat.DemandArmatureLink();

            harmony.Patch(ArmatureCompat.ArmatureLinkApply, prefix: Hook(nameof(Begin)), finalizer: Hook(nameof(End)));
            harmony.Patch(UploadCompat.HookMethod, prefix: Hook(nameof(ReportUploading)));
        }

        private static void Begin() {
            suppress = Instance?.Enabled == true;
        }

        private static Exception End(Exception __exception) {
            suppress = false;
            return __exception;
        }

        /**
         * Apply reads the upload hook once, up front, to decide on debug components. Only that
         * read is overridden: later reads in the phase (deletion prevention while pruning,
         * exception reporting) must see the real upload state.
         */
        private static bool ReportUploading(ref bool __result) {
            if (!suppress) return true;
            suppress = false;
            __result = true;
            return false;
        }
    }
}
