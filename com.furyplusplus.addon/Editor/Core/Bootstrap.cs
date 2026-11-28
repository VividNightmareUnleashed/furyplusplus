using System;
using System.IO;
using HarmonyLib;
using UnityEditor;

namespace FuryPlusPlus {
    [InitializeOnLoad]
    internal static class Bootstrap {
        internal const string HarmonyId = "com.furyplusplus.optimizer";
        private const string BlockedDialogShownKey = "FuryPlusPlus.BlockedDialogShown";
        private static readonly string WelcomeMarkerPath = Path.Combine("UserSettings", "FuryPlusPlusWelcome.txt");

        private static readonly Harmony Harmony = new Harmony(HarmonyId);

        internal static VrcfuryCompat Compat { get; private set; }

        /** Why Fury++ is fully inactive (master switch off, VRCFury missing), or null. */
        internal static string DisabledReason { get; private set; }

        static Bootstrap() {
            AssemblyReloadEvents.beforeAssemblyReload += Unpatch;
            // Entering play mode with a domain reload (Unity's default) bakes the scene's avatars
            // before the first editor tick: VRCFury's scene processor runs as the scene loads and
            // NDMF's apply-on-play in Awake. A delayCall would install after that bake, so it would
            // run on stock VRCFury. Install now in that case; otherwise wait a tick as usual.
            if (!EditorApplication.isPlayingOrWillChangePlaymode) {
                EditorApplication.delayCall += Initialize;
                return;
            }
            try {
                Initialize();
            } catch (Exception e) {
                Log.Warn("Could not start before the play-mode bake; starting a tick later: " + e.Message);
                EditorApplication.delayCall += Initialize;
            }
        }

        /** Also called by the settings window when the master switch is turned back on. */
        internal static void Initialize() {
            Unpatch();
            Compat = null;
            DisabledReason = null;

            Coexistence.SuppressQuickFury(Harmony);
            if (!Settings.MasterEnabled) {
                DisabledReason = "master switch off";
                Log.Info("Disabled by master switch.");
                return;
            }

            MaybeShowWelcome();
            OnlineChecks.Initialize();

            if (!VrcfuryCompat.TryCreate(out var compat, out var error)) {
                DisabledReason = error;
                Log.Warn("Disabled: " + error);
                return;
            }

            Compat = compat;
            if (compat.BlockReason == null) {
                try {
                    // Before the modules: their Install() registers phase hooks.
                    BuildPhaseHooks.Install(Harmony, compat);
                } catch (Exception e) {
                    Log.Warn("Build phase hooks unavailable; modules that need them stay off: " + e.Message);
                }
            }
            ModuleRegistry.InstallAll(Harmony, compat);
            if (compat.BlockReason != null) WarnBlocked(compat);
        }

        /** Once per project: the marker lives in UserSettings because EditorPrefs is machine-wide. */
        private static void MaybeShowWelcome() {
            try {
                if (File.Exists(WelcomeMarkerPath)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(WelcomeMarkerPath));
                File.WriteAllText(WelcomeMarkerPath, "0.1.0");
            } catch (Exception e) {
                // Without a marker the window would open on every reload.
                Log.Warn("Could not save the welcome marker; skipping the welcome window: " + e.Message);
                return;
            }
            EditorApplication.delayCall += SettingsWindow.Open;
        }

        /** A blocked version turns every optimization off, so say so in a dialog once per session. */
        private static void WarnBlocked(VrcfuryCompat compat) {
            var message = $"Fury++ optimizations are off for VRCFury {compat.PackageVersion}. {compat.BlockReason}";
            Log.Warn(message);
            if (UnityEngine.Application.isBatchMode || SessionState.GetBool(BlockedDialogShownKey, false)) return;
            SessionState.SetBool(BlockedDialogShownKey, true);
            EditorApplication.delayCall += () => {
                if (EditorUtility.DisplayDialog("Fury++: optimizations off",
                        message + "\n\nAvatars bake with stock VRCFury until Fury++ or VRCFury is updated.",
                        "Open Fury++", "Close")) {
                    SettingsWindow.Open();
                }
            };
        }

        private static void Unpatch() {
            try {
                Harmony.UnpatchAll(HarmonyId);
            } catch (Exception e) {
                Log.Warn("Failed to remove old patches: " + e.Message);
            }
            // Shared patch scopes remember that they patched; a re-initialize must patch again.
            BakeChainAnchor.NotifyUnpatched();
            CompressorScope.NotifyUnpatched();
        }
    }
}
