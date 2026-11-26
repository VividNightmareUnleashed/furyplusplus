using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FuryPlusPlus {
    /**
     * On-disk bake-cache snapshots: the processed avatar as a prefab plus copies of every transient
     * dependency (VRCFury temp assets, NDMF __Generated containers, in-memory bake products), in
     * an embedded package NDMF and VRCFury never clean:
     *
     *   Packages/com.furyplusplus.bakecache/Snapshots/<key>/
     *     avatar.prefab  snapshot.json  container-NNN.asset  tex-NNN-*.asset
     *
     * A snapshot is valid only when its sidecar's hashes match the live fingerprint. The sidecar
     * is written last, so a folder without one is garbage. Every failure leaves the bake untouched.
     */
    internal static class BakeCacheSnapshotStore {
        /** v2: containers are binary-serialized. */
        internal const int SnapshotFormatVersion = 2;
        private const string PackageName = "com.furyplusplus.bakecache";
        private const string PackageAssetRoot = "Packages/" + PackageName;
        private const string SnapshotsFolder = PackageAssetRoot + "/Snapshots";
        /** NDMF's cap: bigger containers reimport slowly and risk sub-asset issues. */
        private const int MaxObjectsPerContainer = 256;

        [Serializable]
        internal class SnapshotMeta {
            public int formatVersion;
            public string hierarchyHash;
            public string assetsHash;
            public string configHash;
            public string generatedHash;
            public string addonVersion;
            public string vrcfuryVersion;
            public string vrcfuryMvid;
            public string unityVersion;
            public string createdUtc;
            public double chainSeconds;
            public int clonedObjects;
            public int containerCount;
            public int textureCount;
        }

        internal sealed class Snapshot {
            internal SnapshotMeta Meta;
            internal GameObject Prefab;
            internal string Folder;
        }

        private static bool bootstrapScheduled;

        private static bool IsMounted => AssetDatabase.IsValidFolder(PackageAssetRoot);

        internal static string SnapshotFolder(string key) => SnapshotsFolder + "/" + key;

        internal static bool IsCompatible(SnapshotMeta meta, BakeFingerprint.Result live,
            string vrcfuryVersion, string vrcfuryMvid) {
            return meta != null && live != null
                   && meta.formatVersion == SnapshotFormatVersion
                   && !string.IsNullOrEmpty(meta.hierarchyHash)
                   && meta.hierarchyHash == live.HierarchyHash
                   && meta.assetsHash == live.AssetsHash
                   && meta.configHash == live.ConfigHash
                   && meta.generatedHash == live.GeneratedHash
                   && meta.vrcfuryVersion == vrcfuryVersion
                   && meta.vrcfuryMvid == vrcfuryMvid;
        }

        /** Called from the replay module's Install. */
        internal static void Init() {
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            ScheduleBootstrapIfNeeded();
        }

        private static void OnPlayModeChanged(PlayModeStateChange state) {
            if (state == PlayModeStateChange.EnteredEditMode) ScheduleBootstrapIfNeeded();
        }

        /**
         * Creating the embedded package triggers a UPM resolve, which must never race a bake, so it
         * only happens from an edit-mode delayCall; a capture that finds it missing retries on play exit.
         */
        private static void ScheduleBootstrapIfNeeded() {
            if (IsMounted || bootstrapScheduled) return;
            bootstrapScheduled = true;
            EditorApplication.delayCall += () => {
                bootstrapScheduled = false;
                TryBootstrap();
            };
        }

        private static void TryBootstrap() {
            if (IsMounted || Application.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (BakeCacheReplayModule.Instance?.Enabled != true) return;
            try {
                var dir = Path.GetFullPath(PackageAssetRoot);
                Directory.CreateDirectory(dir);
                var manifest = Path.Combine(dir, "package.json");
                var json = "{\n"
                           + "  \"name\": \"" + PackageName + "\",\n"
                           + "  \"displayName\": \"FuryPlusPlus Bake Cache\",\n"
                           + "  \"version\": \"0.0.0\",\n"
                           + "  \"description\": \"Generated bake-cache snapshots. Safe to delete; rebuilt on the next bake.\",\n"
                           + "  \"hideInEditor\": false\n"
                           + "}\n";
                if (!File.Exists(manifest) || File.ReadAllText(manifest) != json) {
                    File.WriteAllText(manifest, json);
                }
                UnityEditor.PackageManager.Client.Resolve();
            } catch (Exception e) {
                Log.Warn("Bake cache package could not be created: " + e.Message);
            }
        }

        /** The snapshot for this key if it matches the live fingerprint and is complete on disk. */
        internal static bool TryLoad(string key, BakeFingerprint.Result live, out Snapshot snapshot) {
            snapshot = null;
            try {
                var folder = SnapshotFolder(key);
                var sidecar = Path.GetFullPath(folder + "/snapshot.json");
                if (!File.Exists(sidecar)) return false;
                var meta = JsonUtility.FromJson<SnapshotMeta>(File.ReadAllText(sidecar));
                var compat = Bootstrap.Compat;
                if (!IsCompatible(meta, live, compat?.PackageVersion, compat?.ModuleVersionId.ToString())) {
                    return false;
                }
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(folder + "/avatar.prefab");
                if (prefab == null) return false;
                for (var i = 0; i < meta.containerCount; i++) {
                    if (AssetDatabase.LoadMainAssetAtPath($"{folder}/container-{i:000}.asset") == null) return false;
                }
                if (meta.textureCount > 0) {
                    var textures = Directory.GetFiles(Path.GetFullPath(folder), "tex-*.asset", SearchOption.TopDirectoryOnly);
                    if (textures.Length < meta.textureCount) return false;
                }
                snapshot = new Snapshot { Meta = meta, Prefab = prefab, Folder = folder };
                return true;
            } catch {
                return false;
            }
        }

        /**
         * Snapshot the processed avatar after a successful chain: clone it under an inactive holder
         * (no Awake mid-play), copy its transient dependencies into cache assets, rewire the clone,
         * save the prefab, verify nothing transient survived, and write the sidecar last.
         */
        internal static void Capture(GameObject processedAvatar, string key,
            BakeFingerprint.Result fingerprint, double chainSeconds) {
            if (!IsMounted) {
                ScheduleBootstrapIfNeeded();
                Log.Info("Bake cache: cache package not mounted yet; the snapshot will be " +
                         "captured on a later bake.");
                return;
            }
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var phases = new StringBuilder();
            var phaseStartMs = 0L;
            void Phase(string name) {
                phases.Append(name).Append('=').Append(timer.ElapsedMilliseconds - phaseStartMs).Append("ms ");
                phaseStartMs = timer.ElapsedMilliseconds;
            }
            var folder = SnapshotFolder(key);
            GameObject holder = null;
            try {
                Progress("Cloning the processed avatar…", 0.05f);
                holder = new GameObject("FuryPlusPlus BakeCache Capture") { hideFlags = HideFlags.HideAndDontSave };
                holder.SetActive(false);
                var clone = Object.Instantiate(processedAvatar, holder.transform);
                clone.name = BakeFingerprint.NormalizeAvatarName(processedAvatar.name);
                PrepareForSave(clone);
                Phase("clone");

                Progress("Collecting transient bake outputs…", 0.15f);
                var cloneRoot = clone.transform;
                var components = CollectSerializableComponents(clone);
                var walk = ObjectGraphCloner.Walk(components, obj => Classify(obj, cloneRoot), CanHoldReferences);
                Phase("walk");
                if (walk.HasRejections) {
                    Log.Info("Bake cache: snapshot refused — the processed avatar references " +
                             "objects that cannot be cached: " + DescribeSample(walk.Rejected));
                    return;
                }

                Progress($"Copying {walk.ToClone.Count} bake outputs…", 0.3f);
                var map = ObjectGraphCloner.CloneAll(walk.ToClone);
                Phase("copy");
                Progress("Writing snapshot assets…", 0.45f);
                try {
                    AssetDatabase.DeleteAsset(folder);
                    if (!AssetDatabase.IsValidFolder(SnapshotsFolder)) {
                        AssetDatabase.CreateFolder(PackageAssetRoot, "Snapshots");
                    }
                    AssetDatabase.CreateFolder(SnapshotsFolder, key);
                    PersistCopies(folder, walk.ToClone, map, out var containerCount, out var textureCount);
                    AssetDatabase.SaveAssets();
                    Phase("persist");

                    Progress("Rewiring references onto the snapshot…", 0.65f);
                    var remapTargets = new List<Object>(components);
                    remapTargets.AddRange(map.Values);
                    ObjectGraphCloner.Remap(remapTargets, map, CanHoldReferences);
                    Phase("remap");

                    Progress("Saving the avatar prefab…", 0.8f);
                    var prefab = PrefabUtility.SaveAsPrefabAsset(clone, folder + "/avatar.prefab", out var savedOk);
                    if (!savedOk || prefab == null) throw new InvalidOperationException("prefab save failed");
                    Phase("prefab");

                    // Every reference from the saved objects must land on a persisted, non-transient
                    // asset or inside the prefab; a missed transient would break the replay next session.
                    Progress("Verifying the snapshot…", 0.92f);
                    var verifyRoots = CollectSerializableComponents(prefab);
                    verifyRoots.AddRange(map.Values);
                    var leaks = ObjectGraphCloner.Walk(verifyRoots, VerifyClassify, CanHoldReferences);
                    Phase("verify");
                    if (leaks.HasRejections) {
                        AssetDatabase.DeleteAsset(folder);
                        Log.Warn("Bake cache: snapshot discarded — a transient reference " +
                                 "survived capture: " + DescribeSample(leaks.Rejected));
                        return;
                    }

                    var compat = Bootstrap.Compat;
                    var meta = new SnapshotMeta {
                        formatVersion = SnapshotFormatVersion,
                        hierarchyHash = fingerprint.HierarchyHash,
                        assetsHash = fingerprint.AssetsHash,
                        configHash = fingerprint.ConfigHash,
                        generatedHash = fingerprint.GeneratedHash,
                        addonVersion = Versions.FuryPlusPlus,
                        vrcfuryVersion = compat?.PackageVersion,
                        vrcfuryMvid = compat?.ModuleVersionId.ToString(),
                        unityVersion = Application.unityVersion,
                        createdUtc = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                        chainSeconds = chainSeconds,
                        clonedObjects = walk.ToClone.Count,
                        containerCount = containerCount,
                        textureCount = textureCount,
                    };
                    File.WriteAllText(Path.GetFullPath(folder + "/snapshot.json"), JsonUtility.ToJson(meta, true));
                    timer.Stop();
                    Log.Info($"Bake cache: captured snapshot for '{clone.name}' in " +
                             $"{timer.Elapsed.TotalSeconds:F1}s ({walk.ToClone.Count} transient " +
                             $"objects, {containerCount} containers, {textureCount} textures; " +
                             $"{phases.ToString().TrimEnd()}).");
                } finally {
                    // Copies that never made it into an asset would leak into the play session.
                    foreach (var copy in map.Values) {
                        if (copy != null && string.IsNullOrEmpty(AssetDatabase.GetAssetPath(copy))) {
                            Object.DestroyImmediate(copy);
                        }
                    }
                }
            } catch (Exception e) {
                Log.Warn("Bake cache: snapshot capture failed (bake unaffected): " + e.Message);
                try {
                    AssetDatabase.DeleteAsset(folder);
                } catch {
                    // best-effort partial cleanup
                }
            } finally {
                if (holder != null) Object.DestroyImmediate(holder);
                EditorUtility.ClearProgressBar();
            }
        }

        /** Not Transforms: they serialize only hierarchy links, and the clone root's parent is the holder. */
        private static List<Object> CollectSerializableComponents(GameObject root) {
            var components = new List<Object>();
            foreach (var component in root.GetComponentsInChildren<Component>(true)) {
                if (component != null && !(component is Transform)) components.Add(component);
            }
            return components;
        }

        private static void PersistCopies(string folder, IReadOnlyList<Object> originals,
            IReadOnlyDictionary<Object, Object> copies, out int containerCount, out int textureCount) {
            containerCount = 0;
            textureCount = 0;
            AssetDatabase.StartAssetEditing();
            try {
                BakeCacheContainer container = null;
                var inContainer = 0;
                foreach (var original in originals) {
                    var copy = copies[original];
                    // Textures get their own files so a new one never reimports a shared container.
                    if (copy is Texture2D) {
                        AssetDatabase.CreateAsset(copy,
                            $"{folder}/tex-{textureCount:000}-{BakeFingerprint.SanitizeKey(copy.name)}.asset");
                        textureCount++;
                        continue;
                    }
                    if (container == null || inContainer >= MaxObjectsPerContainer) {
                        container = ScriptableObject.CreateInstance<BakeCacheContainer>();
                        container.name = $"container-{containerCount:000}";
                        AssetDatabase.CreateAsset(container, $"{folder}/container-{containerCount:000}.asset");
                        containerCount++;
                        inContainer = 0;
                    }
                    AssetDatabase.AddObjectToAsset(copy, container);
                    inContainer++;
                }
            } finally {
                AssetDatabase.StopAssetEditing();
            }
        }

        /** Native modal bar: the only UI that renders inside a blocking editor operation. */
        internal static void Progress(string label, float fraction) {
            EditorUtility.DisplayProgressBar("FuryPlusPlus Bake Cache", label, fraction);
        }

        /** Settings button: drop every snapshot and every fingerprint record and dump. */
        internal static void ClearAll() {
            try {
                AssetDatabase.DeleteAsset(SnapshotsFolder);
                if (Directory.Exists(BakeFingerprint.DirPath)) Directory.Delete(BakeFingerprint.DirPath, true);
                Log.Info("Bake cache cleared (snapshots and fingerprint records).");
            } catch (Exception e) {
                Log.Warn("Bake cache clear failed: " + e.Message);
            }
        }

        private static string DescribeSample(IReadOnlyList<Object> objects) {
            var parts = new List<string>();
            for (var i = 0; i < objects.Count && i < 3; i++) {
                var obj = objects[i];
                if (obj == null) continue;
                var path = AssetDatabase.GetAssetPath(obj);
                parts.Add(string.IsNullOrEmpty(path) ? obj.GetType().Name + " '" + obj.name + "'" : path);
            }
            if (objects.Count > 3) parts.Add($"… +{objects.Count - 3} more");
            return string.Join(", ", parts);
        }

        /**
         * Meshes and textures hold no object references, but SerializedObject would visit their bulk
         * data property by property; skipping them cut graph passes from ~16s to ~2s.
         */
        private static bool CanHoldReferences(Object obj) => !(obj is Mesh || obj is Texture);

        private static ObjectGraphCloner.RefKind Classify(Object obj, Transform cloneRoot) {
            var transform = obj is GameObject go ? go.transform : (obj as Component)?.transform;
            if (transform != null) {
                // Inside the clone or a prefab asset: keep. Any other scene object: refuse.
                return transform.IsChildOf(cloneRoot) || !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(obj))
                    ? ObjectGraphCloner.RefKind.AsIs
                    : ObjectGraphCloner.RefKind.Reject;
            }
            // No asset path: an in-memory bake product (the no-disk-save module leaves all output so).
            var path = AssetDatabase.GetAssetPath(obj);
            return string.IsNullOrEmpty(path) || BakeFingerprint.IsTransientPath(path)
                ? ObjectGraphCloner.RefKind.Clone
                : ObjectGraphCloner.RefKind.AsIs;
        }

        private static ObjectGraphCloner.RefKind VerifyClassify(Object obj) {
            var path = AssetDatabase.GetAssetPath(obj);
            // Prefab-internal objects report the prefab's path, so a pathless GameObject or
            // Component means a scene reference survived.
            if (string.IsNullOrEmpty(path)) return ObjectGraphCloner.RefKind.Reject;
            return !(obj is GameObject || obj is Component) && BakeFingerprint.IsTransientPath(path)
                ? ObjectGraphCloner.RefKind.Reject
                : ObjectGraphCloner.RefKind.AsIs;
        }

        /** Drop DontSaveInEditor components, then clear hide flags so the rest saves. */
        private static void PrepareForSave(GameObject root) {
            foreach (var component in root.GetComponentsInChildren<Component>(true)) {
                if (component != null && !(component is Transform)
                    && (component.hideFlags & HideFlags.DontSaveInEditor) != 0) {
                    Object.DestroyImmediate(component);
                }
            }
            foreach (var transform in root.GetComponentsInChildren<Transform>(true)) {
                transform.gameObject.hideFlags = HideFlags.None;
                foreach (var component in transform.GetComponents<Component>()) {
                    if (component != null) component.hideFlags = HideFlags.None;
                }
            }
        }
    }
}
