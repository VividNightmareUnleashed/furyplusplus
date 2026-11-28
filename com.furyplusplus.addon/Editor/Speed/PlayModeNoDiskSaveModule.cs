using System;
using HarmonyLib;
using UnityEditor;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * Skips VRCFury's end-of-bake disk serialization in play-mode builds. Each
     * SaveAssetsService.Run(controllers) transaction still runs, so controllers and references are
     * finalized in memory, but SaveAsset/AttachAsset and SaveAssetsSession.Finish are no-ops: play
     * mode runs off in-memory objects (Av3Emu and Gesture Manager audited). Scoping the controller
     * overload also covers the parameter compressor's late re-save.
     *
     * VRCFury's per-tick prune destroys factory-created objects without an asset path, which would
     * tear the unsaved avatar apart, so it is suppressed until play mode exits. A domain reload while
     * playing loses the in-memory bake. Never active for uploads.
     */
    internal sealed class PlayModeNoDiskSaveModule : Module<PlayModeNoDiskSaveModule> {
        internal override string Id => "playModeNoDiskSave";
        internal override string DisplayName => "Keep play-mode bakes in memory";
        internal override bool Experimental => true;
        internal override ModuleKind Kind => ModuleKind.Speed;
        internal override string SettingsGroup => "Play-mode iteration";
        internal override bool DefaultEnabled => false;
        internal override string Description =>
            "Play-mode bakes skip writing their assets to disk; uploads are never affected. A " +
            "script recompile while playing loses the bake, so exit and re-enter play mode after " +
            "one.";

        private static string lastStats;
        private static int lastSkippedWrites;
        private static bool scopeActive;
        private static bool suppressPruneThisPlay;
        private static int skippedWrites;
        private static int skippedFinishes;
        private static bool subscribed;

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            SaveAssetsCompat.DemandNoDiskSave();
            UploadCompat.DemandCore();

            harmony.Patch(SaveAssetsCompat.SaveAssetsRunTransaction,
                prefix: Hook(nameof(RunPrefix)), finalizer: Hook(nameof(RunFinalizer)));
            harmony.Patch(SaveAssetsCompat.SaveAsset2, prefix: Hook(nameof(SkipInScope)));
            harmony.Patch(SaveAssetsCompat.SaveAsset3, prefix: Hook(nameof(SkipInScope)));
            harmony.Patch(SaveAssetsCompat.AttachAsset, prefix: Hook(nameof(SkipInScope)));
            harmony.Patch(SaveAssetsCompat.Finish, prefix: Hook(nameof(SkipFinishInScope)));
            harmony.Patch(SaveAssetsCompat.FactoryPrune, prefix: Hook(nameof(PrunePrefix)));

            if (!subscribed) {
                subscribed = true;
                EditorApplication.playModeStateChanged += state => {
                    if (state == PlayModeStateChange.EnteredEditMode) suppressPruneThisPlay = false;
                };
            }
        }

        internal override string ReportStats() => lastStats;

        // Edit-mode and upload bakes skip nothing; they must not show the last play-mode bake's count.
        internal override void ResetStats() {
            lastStats = null;
            lastSkippedWrites = 0;
        }

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) {
            return lastSkippedWrites > 0
                ? ($"{Count(lastSkippedWrites, "disk write")} skipped last bake", lastStats)
                : ((string, string)?)null;
        }

        private static void RunPrefix() {
            // An unknown upload state assumes uploading, so it never skips.
            scopeActive = Instance?.Enabled == true && Application.isPlaying
                          && !UploadCompat.IsActuallyUploading(assumeOnFailure: true);
            if (scopeActive) {
                suppressPruneThisPlay = true;
                skippedWrites = 0;
                skippedFinishes = 0;
            }
        }

        private static Exception RunFinalizer(Exception __exception) {
            if (scopeActive) {
                scopeActive = false;
                if (skippedWrites > 0) {
                    Log.Info($"Play-mode bake kept in memory: skipped {skippedWrites} disk write(s) " +
                             "(assets are not persisted; exit/re-enter play after script changes).");
                    lastStats = $"skippedWrites={skippedWrites} finishTransactions={skippedFinishes}";
                    lastSkippedWrites = skippedWrites;
                }
            }
            return __exception;
        }

        private static bool SkipInScope() {
            if (!scopeActive) return true;
            skippedWrites++;
            return false;
        }

        private static bool SkipFinishInScope() {
            if (!scopeActive) return true;
            skippedWrites++;
            skippedFinishes++;
            return false;
        }

        private static bool PrunePrefix() => !(suppressPruneThisPlay && Application.isPlaying);
    }
}
