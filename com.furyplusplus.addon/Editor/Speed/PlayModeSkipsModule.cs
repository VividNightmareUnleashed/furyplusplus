using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * Skips VRCFury services that only serve an SDK upload rule or upload-time warnings during
     * play-mode builds: FixMipmapStreamingService (clones textures and materials for mipmap
     * validation), FixMenuIconTexturesService (resizes menu icons) and FinalValidationService
     * (warnings only). Services users test in play mode (bounds, Quest material stripping,
     * audio/contact fixes) are deliberately kept.
     */
    internal sealed class PlayModeSkipsModule : Module<PlayModeSkipsModule> {
        // The skips change the play-mode avatar, so they count for the bake-cache key.
        internal static readonly ModuleOption SkipMipmapStreaming = new ModuleOption(
            "skipMipmapStreaming", "Skip mipmap-streaming fix", true,
            "Skips cloning textures and materials to satisfy an SDK rule that only upload " +
            "validation checks.",
            affectsBakeOutput: true);
        internal static readonly ModuleOption SkipMenuIconFixes = new ModuleOption(
            "skipMenuIconFixes", "Skip menu icon resize and compression", true,
            "Menu icons work untouched in play mode.",
            affectsBakeOutput: true);
        internal static readonly ModuleOption SkipFinalValidation = new ModuleOption(
            "skipFinalValidation", "Skip final validation warnings", true,
            "Parameter and contact count warnings still appear on uploads.",
            affectsBakeOutput: true);

        internal override string Id => "playModeSkips";
        internal override string DisplayName => "Skip upload-only passes in play mode";
        internal override ModuleKind Kind => ModuleKind.Speed;
        internal override string SettingsGroup => "Play-mode iteration";
        internal override string Description =>
            "Skips VRCFury passes that only matter for uploads when building for play mode. " +
            "Uploads are never affected.";
        internal override IReadOnlyList<ModuleOption> Options { get; } =
            new[] { SkipMipmapStreaming, SkipMenuIconFixes, SkipFinalValidation };

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            UploadCompat.DemandCore();
            PlayModeCompat.DemandCore();

            harmony.Patch(PlayModeCompat.MipmapApply, prefix: Hook(nameof(SkipMipmap)));
            harmony.Patch(PlayModeCompat.MenuIconApply, prefix: Hook(nameof(SkipMenuIcons)));
            harmony.Patch(PlayModeCompat.ValidationApply, prefix: Hook(nameof(SkipValidation)));
        }

        private static bool SkipMipmap() => !ShouldSkip(SkipMipmapStreaming);
        private static bool SkipMenuIcons() => !ShouldSkip(SkipMenuIconFixes);
        private static bool SkipValidation() => !ShouldSkip(SkipFinalValidation);

        /** Each patched Apply runs once per bake, so these are phase-boundary pref reads. */
        private static bool ShouldSkip(ModuleOption option) {
            try {
                // Never skip a maybe-upload: a failed upload check assumes uploading.
                var module = Instance;
                return module != null && module.Enabled && module.IsOn(option) && Application.isPlaying
                       && !UploadCompat.IsActuallyUploading(assumeOnFailure: true);
            } catch (Exception e) {
                Log.Warn("Play-mode skip fell back to VRCFury: " + e.Message);
                return false;
            }
        }
    }
}
