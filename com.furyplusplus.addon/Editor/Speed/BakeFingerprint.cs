using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * Conservative hash of everything that could influence a bake: the avatar hierarchy and its
     * serialized components with stable references, the content of every referenced asset, and
     * the build configuration (versions, output-affecting settings, NDMF plugins, SDK
     * preprocessor callbacks). Changing what goes into a hash invalidates every record and snapshot.
     */
    internal static class BakeFingerprint {
        internal sealed class Result {
            internal string HierarchyHash;
            internal string AssetsHash;
            internal string ConfigHash;
            internal string GeneratedHash;
            /** How long Compute took, for telemetry. */
            internal long Milliseconds;
            /** The avatar references NDMF/MA-generated or VRCFury temp assets. */
            internal bool UpstreamGenerated;
            /** "scene:<path>" references to objects outside the avatar. */
            internal readonly List<string> ExternalSceneRefs = new List<string>();
            /**
             * Generated references before the chain mean leaked state, and a prefab round-trip
             * would sever external scene references, so either rules out a replay.
             */
            internal bool ReplayEligible => !UpstreamGenerated && ExternalSceneRefs.Count == 0;
        }

        /** Fingerprint records and debug dumps, outside the Unity project. */
        internal static string DirPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FuryPlusPlus", "BakeCache");

        private static readonly Regex InstanceRef = new Regex("\\{\"instanceID\":(-?\\d+)\\}");
        private static readonly Regex GuidRef = new Regex(
            "\\{\"fileID\":(-?\\d+),\"guid\":\"([0-9a-f]{32})\",\"type\":\\d+\\}");
        // Non-negative only: -1 and -2 are Unity's "unset" and "null" markers and stay as they are.
        private static readonly Regex ManagedReferenceId = new Regex("\"rid\":(\\d+)");

        internal static Result Compute(GameObject avatar, string dumpPrefix) {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var result = new Result();
            var assetPaths = new SortedSet<string>(StringComparer.Ordinal);
            var generatedPaths = new SortedSet<string>(StringComparer.Ordinal);
            var hierarchy = BuildHierarchy(avatar, result, assetPaths, generatedPaths);
            var assets = DescribeAssets(assetPaths);
            var generated = DescribeAssets(generatedPaths);
            var config = DescribeConfig();

            // To chase fingerprint instability: set the pref, bake twice, diff the -prev/-curr files.
            if (EditorPrefs.GetBool(Settings.KeyPrefix + "bakeCache.debugDump", false)) {
                try {
                    Directory.CreateDirectory(DirPath);
                    foreach (var (name, text) in new[] {
                                 ("hierarchy", hierarchy), ("assets", assets), ("config", config), ("generated", generated)
                             }) {
                        var current = Path.Combine(DirPath, $"debug-{dumpPrefix}{name}-curr.txt");
                        if (File.Exists(current)) {
                            File.Copy(current, Path.Combine(DirPath, $"debug-{dumpPrefix}{name}-prev.txt"), true);
                        }
                        File.WriteAllText(current, text);
                    }
                } catch {
                    // diagnostics only
                }
            }

            result.HierarchyHash = Sha(hierarchy);
            result.AssetsHash = Sha(assets);
            result.ConfigHash = Sha(config);
            result.GeneratedHash = Sha(generated);
            result.Milliseconds = timer.ElapsedMilliseconds;
            return result;
        }

        /** Parity diagnostic: the stabilized hierarchy after a real bake and after a replay, for diffing. */
        internal static void DumpParity(GameObject avatar, string fileName) {
            if (!EditorPrefs.GetBool(Settings.KeyPrefix + "bakeCache.parityDump", false)) return;
            try {
                Directory.CreateDirectory(DirPath);
                File.WriteAllText(Path.Combine(DirPath, fileName),
                    BuildHierarchy(avatar, new Result(), new SortedSet<string>(), new SortedSet<string>()));
            } catch {
                // diagnostics only
            }
        }

        private static string DescribeAssets(IEnumerable<string> paths) {
            var text = new StringBuilder();
            foreach (var path in paths) {
                text.Append(path).Append('#').Append(AssetDatabase.GetAssetDependencyHash(path).ToString()).Append('\n');
            }
            return text.ToString();
        }

        private static string DescribeConfig() {
            var config = new StringBuilder();
            config.Append("target:").Append(EditorUserBuildSettings.activeBuildTarget).Append('\n');
            config.Append("unity:").Append(Application.unityVersion).Append('\n');
            var compat = Bootstrap.Compat;
            config.Append("vrcfury:").Append(compat?.PackageVersion).Append(':')
                .Append(compat?.ModuleVersionId).Append('\n');
            // Output-affecting settings only, so a speed or cosmetic toggle never churns the cache.
            config.Append("modules:").Append(ModuleRegistry.DescribeOutputConfig()).Append('\n');
            // NDMF plugins (Modular Avatar and others) are not SDK preprocess callbacks.
            config.Append("ndmf:").Append(PreprocessChainCompat.DescribeNdmfPlugins()).Append('\n');
            foreach (var callback in TypeCache
                         .GetTypesDerivedFrom<VRC.SDKBase.Editor.BuildPipeline.IVRCSDKPreprocessAvatarCallback>()
                         .Where(type => !type.IsAbstract)
                         .OrderBy(type => type.FullName, StringComparer.Ordinal)) {
                config.Append("pre:").Append(callback.FullName).Append(':')
                    .Append(callback.Assembly.GetName().Version).Append('\n');
            }
            return config.ToString();
        }

        private static string BuildHierarchy(GameObject avatar, Result result,
            SortedSet<string> assetPaths, SortedSet<string> generatedPaths) {
            var root = avatar.transform;
            var stableRefs = new Dictionary<long, string>();

            // Generated containers get random sub-asset ids on every regeneration, so they are named
            // by file only; their content joins the generated hash, so a regeneration is a named miss.
            string Generated(string path) {
                result.UpstreamGenerated = true;
                generatedPaths.Add(path);
                return "generated:" + Path.GetFileName(path);
            }

            // Relative inside the avatar: the root's name and scene position vary per initiator.
            string SceneRef(Transform transform, string suffix) {
                if (transform.IsChildOf(root)) return "scene:~/" + HierarchyPath(transform, root) + suffix;
                var external = "scene:" + HierarchyPath(transform) + suffix;
                result.ExternalSceneRefs.Add(external);
                return external;
            }

            string Stable(UnityEngine.Object obj) {
                if (obj == null) return "dead";
                var path = AssetDatabase.GetAssetPath(obj);
                if (!string.IsNullOrEmpty(path)) {
                    if (IsTransientPath(path)) return Generated(path);
                    assetPaths.Add(path);
                    AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out var guid, out long localId);
                    return $"asset:{guid}:{localId}";
                }
                if (obj is GameObject go) return SceneRef(go.transform, "");
                if (obj is Component component) return SceneRef(component.transform, ":" + component.GetType().Name);
                return "mem:" + obj.GetType().Name + ":" + obj.name;
            }

            string StabilizeReference(long instanceId) {
                if (instanceId == 0) return "null";
                if (!stableRefs.TryGetValue(instanceId, out var stable)) {
                    stableRefs[instanceId] = stable = Stable(EditorUtility.InstanceIDToObject((int)instanceId));
                }
                return stable;
            }

            var hierarchy = new StringBuilder();
            foreach (var transform in avatar.GetComponentsInChildren<Transform>(true)) {
                hierarchy.Append(HierarchyPath(transform, root))
                    .Append('|').Append(transform.gameObject.activeSelf ? '1' : '0').Append('\n');
                foreach (var component in transform.GetComponents<Component>()) {
                    if (component == null) {
                        hierarchy.Append("missing-script\n");
                        continue;
                    }
                    if (component is Transform) continue;
                    hierarchy.Append(component.GetType().FullName).Append('#');
                    string json;
                    try {
                        json = EditorJsonUtility.ToJson(component);
                    } catch {
                        json = "unserializable";
                    }
                    json = NormalizeManagedReferenceIds(json);
                    json = InstanceRef.Replace(json, match => StabilizeReference(long.Parse(match.Groups[1].Value)));
                    // Persisted references serialize as fileID+guid: real assets join the asset hash.
                    json = GuidRef.Replace(json, match => {
                        var path = AssetDatabase.GUIDToAssetPath(match.Groups[2].Value);
                        if (string.IsNullOrEmpty(path)) return match.Value;
                        if (IsTransientPath(path)) return Generated(path);
                        assetPaths.Add(path);
                        return match.Value;
                    });
                    hierarchy.Append(json).Append('\n');
                }
            }
            return hierarchy.ToString();
        }

        internal static string HierarchyPath(Transform transform, Transform root = null) {
            var parts = new List<string>();
            for (; transform != null && transform != root; transform = transform.parent) {
                parts.Add(transform.GetSiblingIndex() + ":" + transform.name);
            }
            parts.Reverse();
            return string.Join("/", parts);
        }

        /**
         * A per-bake regenerated container (VRCFury temp package, NDMF/MA __Generated output). The
         * fingerprint and the snapshot store must agree on this for replays to stay faithful.
         */
        internal static bool IsTransientPath(string path) {
            return path.StartsWith("Packages/com.vrcfury.temp") || path.Contains("/__Generated/");
        }

        /** Play-mode initiators append "(Clone)" to the avatar root. */
        internal static string NormalizeAvatarName(string name) => name.Replace("(Clone)", "").Trim();

        /**
         * [SerializeReference] ids are reassigned whenever Unity clones an object, so every
         * VRCFury component on a cloned avatar serialized differently on each bake. Within one
         * component's JSON they are renumbered by first appearance, which keeps which field
         * points at which reference while dropping the per-clone numbers.
         */
        internal static string NormalizeManagedReferenceIds(string json) {
            if (json == null || json.IndexOf("\"rid\":", StringComparison.Ordinal) < 0) return json;
            var ordinals = new Dictionary<string, int>(StringComparer.Ordinal);
            return ManagedReferenceId.Replace(json, match => {
                var id = match.Groups[1].Value;
                if (!ordinals.TryGetValue(id, out var ordinal)) ordinals[id] = ordinal = ordinals.Count;
                return "\"rid\":\"ref" + ordinal + "\"";
            });
        }

        /** Cache identity of an avatar: scene and normalized root name. */
        internal static string AvatarKey(GameObject avatar) =>
            SanitizeKey(avatar.scene.name + "__" + NormalizeAvatarName(avatar.name));

        internal static string SanitizeKey(string raw) {
            var builder = new StringBuilder(raw.Length);
            foreach (var c in raw) {
                builder.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            }
            return builder.ToString();
        }

        private static string Sha(string input) {
            using (var sha = SHA256.Create()) {
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(input)))
                    .Replace("-", "").Substring(0, 32);
            }
        }
    }
}
