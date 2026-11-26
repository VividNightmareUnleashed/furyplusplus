using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FuryPlusPlus {
    /**
     * On a whole-chain fingerprint hit (BakeChainAnchor), skips the NDMF+VRCFury preprocessor chain
     * and restores the avatar in place from its cached processed snapshot; after other successful
     * chains it captures one. A failure before the restore touches the avatar falls back to a normal
     * bake. A failure after that is loud, still skips the chain (baking a half-restored avatar is
     * worse) and deletes the snapshot.
     */
    internal sealed class BakeCacheReplayModule : Module<BakeCacheReplayModule> {
        internal static readonly ModuleOption CaptureOnly = new ModuleOption(
            "captureOnly",
            "Capture snapshots but never replay (validation)",
            false,
            "Captures and refreshes snapshots on every successful bake and logs when a replay would " +
            "have happened, but never restores one. Use it for a few days to check the cache against " +
            "your own avatars before trusting replays.");

        private static readonly ModuleOption[] options = { CaptureOnly };
        private static readonly ReplayParticipant ChainParticipant = new ReplayParticipant();
        private static int replays;
        private static double savedSeconds;

        internal override string Id => "bakeCacheReplay";
        internal override string DisplayName => "Bake cache replay (⚗️EXPERIMENTAL)";
        internal override ModuleKind Kind => ModuleKind.Speed;
        internal override bool DefaultEnabled => false;
        internal override string SettingsGroup => "Play-mode iteration";
        internal override IReadOnlyList<ModuleOption> Options => options;
        internal override string Description =>
            "EXPERIMENTAL. When nothing that could affect the bake changed since the last successful " +
            "play-mode bake, restores the avatar from a cached copy of the processed result and skips " +
            "the whole NDMF+VRCFury preprocessor chain. Play mode still needs Unity's normal startup, " +
            "so entry is faster but not instant, and far lighter on CPU, memory and disk. Snapshots live " +
            "in Packages/com.furyplusplus.bakecache (safe to delete). Uploads are never cached. Avatars " +
            "that reference scene objects outside their own hierarchy are not cached, and AudioLink's " +
            "play-mode refresh is skipped on replayed bakes.";

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            BakeChainAnchor.EnsureInstalled(harmony);
            BakeChainAnchor.Register(ChainParticipant);
            BakeCacheSnapshotStore.Init();
        }

        private static string SavedSecondsText => savedSeconds.ToString("0.0", CultureInfo.InvariantCulture);

        internal override string ReportStats() =>
            replays == 0 ? null : "replays=" + replays + " savedSeconds=" + SavedSecondsText;

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) {
            return replays > 0
                ? ($"replayed {replays} bakes (~{SavedSecondsText}s saved)",
                    "Play-mode bakes skipped by restoring the cached processed avatar.")
                : ((string, string)?)null;
        }

        internal override void DrawExtraSettings() {
            using (new EditorGUILayout.HorizontalScope()) {
                GUILayout.Space(18f);
                if (GUILayout.Button(
                        new GUIContent("Clear bake cache",
                            "Deletes every cached snapshot and fingerprint record; the next " +
                            "play-mode bake starts from scratch."),
                        GUILayout.Width(130f))) {
                    BakeCacheSnapshotStore.ClearAll();
                }
                GUILayout.FlexibleSpace();
            }
        }

        private sealed class ReplayParticipant : BakeChainAnchor.Participant {
            private readonly HashSet<string> ineligibleLogged = new HashSet<string>();
            /** Capture-only mode found a still-valid snapshot: skip the re-capture. */
            private bool snapshotStillValid;

            internal override bool Enabled => ModuleRegistry.IsOn(Instance);

            internal override bool OnChainStart(BakeChainAnchor.ChainContext context) {
                snapshotStillValid = false;
                var fingerprint = context.Fingerprint;
                var avatar = context.Avatar;
                if (!fingerprint.ReplayEligible) {
                    if (ineligibleLogged.Add(context.Key)) {
                        var external = fingerprint.ExternalSceneRefs;
                        var reason = external.Count > 0
                            ? "it references scene objects outside the avatar ("
                              + string.Join(", ", external.GetRange(0, Math.Min(3, external.Count))) + ")"
                            : "it references NDMF/MA-generated assets before the chain ran (leaked state)";
                        Log.Info($"Bake cache: '{avatar.name}' cannot be replay-cached — {reason}.");
                    }
                    return false;
                }
                if (!BakeCacheSnapshotStore.TryLoad(context.Key, fingerprint, out var snapshot)) return false;
                if (Instance.IsOn(CaptureOnly)) {
                    snapshotStillValid = true;
                    Log.Info($"Bake cache: would have REPLAYED '{avatar.name}' " +
                             $"(~{snapshot.Meta.chainSeconds:F1}s) — capture-only validation " +
                             "mode, chain runs normally.");
                    return false;
                }
                // False only before anything destructive: the normal bake runs and its capture
                // refreshes the suspect snapshot.
                return TryReplay(avatar, snapshot);
            }

            internal override void OnChainSuccess(BakeChainAnchor.ChainContext context) {
                if (snapshotStillValid || !context.Fingerprint.ReplayEligible) return;
                BakeCacheSnapshotStore.Capture(context.Avatar, context.Key, context.Fingerprint, context.ChainSeconds);
            }

            internal override void OnPlayModeChanged(PlayModeStateChange state) {
                if (state == PlayModeStateChange.ExitingPlayMode || state == PlayModeStateChange.EnteredEditMode) {
                    ineligibleLogged.Clear();
                }
                // A replay leaves its progress bar up through the silent play transition.
                if (state == PlayModeStateChange.EnteredPlayMode || state == PlayModeStateChange.EnteredEditMode) {
                    EditorUtility.ClearProgressBar();
                }
            }
        }

        /**
         * Restore the avatar in place from the snapshot. Returns true when the chain must be
         * skipped: after a replay, and after a failure mid-restore. Initiators keep and inspect the
         * `obj` reference afterwards, so children and components move onto it; it is never swapped.
         */
        private static bool TryReplay(GameObject obj, BakeCacheSnapshotStore.Snapshot snapshot) {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            GameObject holder = null;
            var destructive = false;
            var keepBar = false;
            try {
                // Materialize everything before touching obj.
                BakeCacheSnapshotStore.Progress($"Loading cached bake for '{obj.name}'…", 0.15f);
                holder = new GameObject("FuryPlusPlus BakeCache Replay") { hideFlags = HideFlags.HideAndDontSave };
                if (obj.scene.IsValid()) {
                    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(holder, obj.scene);
                }
                holder.SetActive(false);
                var shell = Object.Instantiate(snapshot.Prefab, holder.transform);
                var shellRoot = shell.transform;

                BakeCacheSnapshotStore.Progress("Restoring avatar from cache…", 0.55f);
                destructive = true;
                obj.SetActive(false); // no Awake/OnEnable until references are consistent again
                for (var i = obj.transform.childCount - 1; i >= 0; i--) {
                    Object.DestroyImmediate(obj.transform.GetChild(i).gameObject);
                }
                DestroyRootComponents(obj);
                while (shellRoot.childCount > 0) {
                    shellRoot.GetChild(0).SetParent(obj.transform, false);
                }

                // Claim-or-add: AddComponent may already have added a RequireComponent dependency
                // (VRCAvatarDescriptor pulls PipelineManager), which must be claimed, not duplicated.
                var map = new Dictionary<Object, Object> { { shell, obj }, { shellRoot, obj.transform } };
                var claimed = new HashSet<Component>();
                foreach (var source in shell.GetComponents<Component>()) {
                    if (source == null || source is Transform) continue;
                    var destination = obj.GetComponents(source.GetType())
                        .FirstOrDefault(existing => existing != null && !claimed.Contains(existing))
                        ?? obj.AddComponent(source.GetType());
                    if (destination == null) {
                        throw new InvalidOperationException("could not restore component " + source.GetType().Name);
                    }
                    claimed.Add(destination);
                    EditorUtility.CopySerialized(source, destination);
                    map[source] = destination;
                }

                // Point references to the shell root and its components at obj. Transforms are left
                // out: SetParent already rewired them, and a serialized write would corrupt them.
                var targets = new List<Object>();
                foreach (var component in obj.GetComponentsInChildren<Component>(true)) {
                    if (component != null && !(component is Transform)) targets.Add(component);
                }
                ObjectGraphCloner.Remap(targets, map);

                obj.layer = shell.layer;
                try {
                    obj.tag = shell.tag;
                } catch (UnityException) {
                    // tag undefined in this project; cosmetic in play mode
                }
                obj.SetActive(true);
                Object.DestroyImmediate(holder);
                holder = null;

                NdmfCompat.MarkProcessed(obj);
                timer.Stop();
                replays++;
                savedSeconds += snapshot.Meta.chainSeconds;
                Log.Info($"Bake cache: REPLAYED '{obj.name}' in {timer.Elapsed.TotalSeconds:F2}s " +
                         $"(skipped ~{snapshot.Meta.chainSeconds:F1}s bake).");
                // The bar covers the rest of the play transition; OnPlayModeChanged clears it.
                BakeCacheSnapshotStore.Progress("Cache restored — starting play mode…", 0.95f);
                keepBar = true;
                BakeFingerprint.DumpParity(obj, "parity-replay.txt");
                return true;
            } catch (Exception e) {
                if (!destructive) {
                    Log.Warn("Bake cache: replay validation failed; running the normal bake: " + e.Message);
                    return false;
                }
                Log.Error("Bake cache: replay failed MID-RESTORE — the avatar in this play " +
                          "session is torn; exit play mode. The snapshot has been deleted so " +
                          "this cannot recur. " + e);
                try {
                    AssetDatabase.DeleteAsset(snapshot.Folder);
                } catch {
                    // best effort; TryLoad still checks every hash
                }
                return true;
            } finally {
                if (holder != null) Object.DestroyImmediate(holder);
                if (!keepBar) EditorUtility.ClearProgressBar();
            }
        }

        /**
         * Destroy every non-Transform root component, dependents first, so RequireComponent never
         * vetoes a removal mid-restore.
         */
        private static void DestroyRootComponents(GameObject obj) {
            GameObjectUtility.RemoveMonoBehavioursWithMissingScript(obj);
            var remaining = new List<Component>();
            foreach (var component in obj.GetComponents<Component>()) {
                if (component == null || component is Transform || NdmfCompat.IsNdmfActivator(component)) continue;
                remaining.Add(component);
            }
            for (var pass = 0; remaining.Count > 0 && pass < 16; pass++) {
                var required = new HashSet<Type>();
                foreach (var component in remaining) {
                    required.UnionWith(ComponentCompat.RequiredComponentTypes(component));
                }
                var destroyedAny = false;
                for (var i = remaining.Count - 1; i >= 0; i--) {
                    var component = remaining[i];
                    if (required.Any(type => type.IsInstanceOfType(component))) continue;
                    Object.DestroyImmediate(component);
                    remaining.RemoveAt(i);
                    destroyedAny = true;
                }
                if (!destroyedAny) break; // mutual requirement: the force pass below handles it
            }
            for (var i = remaining.Count - 1; i >= 0; i--) {
                if (remaining[i] != null) Object.DestroyImmediate(remaining[i]);
            }
        }
    }
}
