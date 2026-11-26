using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using UnityEditor;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * HasDpsOrTpsMaterial can force Unity to load and introspect every avatar shader. Its result
     * is cached for clean persistent materials, keyed by GUID, local file id and dependency hash,
     * so any material or shader edit changes the key; generated or dirty materials always use the
     * live probe. All results share one LRU-trimmed EditorPrefs entry.
     */
    internal sealed class SpsMaterialProbeCacheModule : Module<SpsMaterialProbeCacheModule> {
        internal override string Id => "spsMaterialProbeCache";
        internal override string DisplayName => "Cache SPS material checks";
        internal override ModuleKind Kind => ModuleKind.Speed;
        internal override string SettingsGroup => "SPS";
        internal override string Description =>
            "Remembers DPS/TPS material check results across bakes for unchanged materials saved " +
            "in the project.";

        private const string MapPrefKey = "com.furyplusplus.spsProbe.map.v2";
        /** About one signature per renderer per avatar state; keeps the stored map under ~20 KB. */
        private const int MaxEntries = 512;

        private static readonly Dictionary<string, Hash128> DependencyHashes =
            new Dictionary<string, Hash128>(StringComparer.Ordinal);
        /** In-memory mirror of the stored map, loaded once per domain. */
        private static SpsProbeResultMap results;
        private static bool runActive;
        private static string probeImplementation;

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            SpsCompat.DemandMaterialProbe();
            probeImplementation = compat.PackageVersion + ":" + compat.ModuleVersionId;

            harmony.Patch(SpsCompat.HasDpsOrTpsMaterial, prefix: Hook(nameof(GetCached)), postfix: Hook(nameof(Store)));
            harmony.Patch(compat.RunMain, prefix: Hook(nameof(HashMaterials)), finalizer: Hook(nameof(RunFinalizer)));
        }

        /**
         * Recomputes the dependency hashes every bake, so edits between bakes are observed. VRCFury
         * holds an AssetDatabase.StartAssetEditing batch open for the whole build, inside which
         * GetAssetDependencyHash defers costly import work; this RunMain prefix runs before that
         * batch opens, and BuildSignature only reads the table.
         */
        private static void HashMaterials(object __0) {
            DependencyHashes.Clear();
            runActive = Instance?.Enabled == true;
            if (!runActive) return;
            EnsureLoaded();

            var avatar = VfGameObjectCompat.Unwrap(__0);
            if (avatar == null) return;
            try {
                foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true)) {
                    foreach (var material in renderer.sharedMaterials) {
                        if (material == null) continue;
                        var path = AssetDatabase.GetAssetPath(material);
                        if (string.IsNullOrEmpty(path) || DependencyHashes.ContainsKey(path)) continue;
                        DependencyHashes[path] = AssetDatabase.GetAssetDependencyHash(path);
                    }
                }
            } catch {
                // A partial table is safe: BuildSignature treats a miss as "don't cache".
            }
        }

        private static bool GetCached(Renderer r, ref bool __result, out string __state) {
            __state = null;
            if (!runActive || r == null) return true;
            try {
                var signature = BuildSignature(r.sharedMaterials);
                if (signature == null) return true;
                var key = Hash128.Compute(signature).ToString();
                if (results.TryGet(key, out var cached)) {
                    __result = cached;
                    return false;
                }
                __state = key;
            } catch {
                // Optional fast path; VRCFury's probe stays authoritative.
            }
            return true;
        }

        private static void Store(string __state, bool __result) {
            if (__state != null) results.Set(__state, __result);
        }

        private static void EnsureLoaded() {
            if (results != null) return;
            results = SpsProbeResultMap.Deserialize(EditorPrefs.GetString(MapPrefKey, ""), MaxEntries);
            // RunFinalizer covers the normal path; these cover bakes that throw before it and
            // recency-only updates still pending at reload.
            AssemblyReloadEvents.beforeAssemblyReload += FlushResults;
            EditorApplication.quitting += FlushResults;
        }

        private static void FlushResults() {
            if (results == null || !results.Dirty) return;
            try {
                EditorPrefs.SetString(MapPrefKey, results.Serialize());
            } catch {
                // Optional fast path; VRCFury's probe stays authoritative.
            }
        }

        private static Exception RunFinalizer(Exception __exception) {
            runActive = false;
            FlushResults();
            return __exception;
        }

        private static string BuildSignature(Material[] materials) {
            var builder = new StringBuilder();
            builder.Append(Application.unityVersion).Append('|').Append(probeImplementation).Append('|');
            foreach (var material in materials) {
                if (material == null) {
                    builder.Append("null;");
                    continue;
                }
                if (EditorUtility.IsDirty(material)) return null;

                var path = AssetDatabase.GetAssetPath(material);
                if (string.IsNullOrEmpty(path)) return null;
                if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out var guid, out long localId)) {
                    return null;
                }
                // Never hash here (inside the asset-editing batch); unhashed materials go uncached.
                if (!DependencyHashes.TryGetValue(path, out var dependencyHash)) return null;
                builder.Append(guid).Append(':').Append(localId).Append(':').Append(dependencyHash).Append(';');
            }
            return builder.ToString();
        }
    }
}
