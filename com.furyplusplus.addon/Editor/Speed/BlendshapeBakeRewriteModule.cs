using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;

namespace FuryPlusPlus {
    /**
     * Output-identical rewrite of BlendshapeOptimizerBuilder.Apply: the skin-invariant curve scan
     * runs once instead of per skin, kept shapes stream from the original mesh (GetMutableMesh
     * clones it, so it keeps all shape data), and baked deltas accumulate in vertex arrays read
     * and written once, in stock's shape order and float32 op sequence. Log text matches stock.
     * Stock picks multi-frame interpolation frames by comparing the weight to the frame count;
     * FixMultiFrameInterpolation (default on) fixes that.
     */
    internal sealed class BlendshapeBakeRewriteModule : Module<BlendshapeBakeRewriteModule> {
        internal static readonly ModuleOption FixMultiFrameInterpolation = new ModuleOption(
            "fixMultiFrameInterpolation", "Fix multi-frame blendshape interpolation", true,
            "Selects interpolation frames by their weights and corrects the extra division " +
            "by 100 below the first frame. Disable for stock-identical behavior, including " +
            "VRCFury's frame-selection and scaling bugs.",
            affectsBakeOutput: true);

        internal override string Id => "blendshapeBakeRewrite";
        internal override string DisplayName => "Fast blendshape optimizer bake";
        internal override ModuleKind Kind => ModuleKind.Speed;
        internal override string SettingsGroup => "Controllers & animation";
        internal override string Description =>
            "Rewrites VRCFury's Blendshape Optimizer bake to avoid gigabytes of array " +
            "churn on dense meshes. Output is bit-identical except the (default-on) " +
            "multi-frame interpolation fix below.";
        internal override IReadOnlyList<ModuleOption> Options { get; } = new[] { FixMultiFrameInterpolation };

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            BlendshapeBakeRewritePatch.Install(harmony);
        }
    }

    internal static class BlendshapeBakeRewritePatch {
        internal static void Install(Harmony harmony) {
            BlendshapeOptimizerCompat.DemandCore();
            ClipCurveCompat.EnsureResolved();
            ReflectionUtils.Demand(ClipCurveCompat.BindingTarget, "VFBinding.target");
            ReflectionUtils.Demand(ClipCurveCompat.BindingPropertyName, "VFBinding.propertyName");
            VfGameObjectCompat.DemandCore();
            harmony.Patch(BlendshapeOptimizerCompat.Apply,
                prefix: new HarmonyMethod(typeof(BlendshapeBakeRewritePatch), nameof(ApplyPrefix)));
        }

        /**
         * Falling back after some skins are done is safe: everything that can throw runs before a
         * skin's mesh is first changed, and stock skips any skin whose remaining shapes are all kept.
         */
        private static bool ApplyPrefix(object __instance) {
            if (BlendshapeBakeRewriteModule.Instance?.Enabled != true) return true;
            try {
                Run(__instance);
                return false;
            } catch (Exception e) {
                Log.Warn("Fast blendshape bake fell back to VRCFury: " + e.Message);
                return true;
            }
        }

        private static void Run(object builder) {
            var globals = BlendshapeOptimizerCompat.Globals.GetValue(builder);
            var keepMmdShapes = ((IEnumerable)BlendshapeOptimizerCompat.AllFeatures.GetValue(globals))
                .Cast<object>()
                .Any(feature => BlendshapeOptimizerCompat.MmdCompatibilityType.IsInstanceOfType(feature));
            var avatarObject = BlendshapeOptimizerCompat.AvatarObject.GetValue(builder);
            var avatar = (VRCAvatarDescriptor)BlendshapeOptimizerCompat.Avatar.GetValue(builder);
            if (VfGameObjectCompat.Unwrap(avatarObject) == null) throw new Exception("no avatar root");

            var fixInterpolation = BlendshapeBakeRewriteModule.Instance.IsOn(
                BlendshapeBakeRewriteModule.FixMultiFrameInterpolation);
            var bindingsByTarget = BuildBlendshapeBindingIndex(builder);

            var logOutput = new StringBuilder();
            var skins = (IEnumerable)BlendshapeOptimizerCompat.GetSkins.Invoke(avatarObject, null);
            foreach (SkinnedMeshRenderer skin in skins) {
                OptimizeSkin(avatarObject, skin, avatar, keepMmdShapes, fixInterpolation, bindingsByTarget, logOutput);
            }
            Debug.Log($"Blendshape Optimizer Actions:\n{logOutput}");
        }

        private static void OptimizeSkin(object avatarObject, SkinnedMeshRenderer skin, VRCAvatarDescriptor avatar,
            bool keepMmdShapes, bool fixInterpolation,
            Dictionary<object, List<(string Blendshape, AnimationCurve Curve)>> bindingsByTarget,
            StringBuilder logOutput) {
            var original = BlendshapeOptimizerCompat.SkinGetMesh.Invoke(null, new object[] { skin }) as Mesh;
            if (original == null) return;
            var blendshapeCount = original.blendShapeCount;
            if (blendshapeCount == 0) return;
            var owner = BlendshapeOptimizerCompat.SkinOwner.Invoke(null, new object[] { skin });
            var path = (string)ReflectionUtils.InvokeUnwrapped(
                BlendshapeOptimizerCompat.OwnerGetPath, owner, new object[] { avatarObject, false, false });

            logOutput.Append($"\n┬─ Optimizing {path}\n");

            var animated = CollectAnimatedBlendshapesForMesh(skin, owner, bindingsByTarget, avatar);
            var keptIds = new HashSet<int>(Enumerable.Range(0, blendshapeCount).Where(id => {
                var name = original.GetBlendShapeName(id);
                return animated.Contains(name)
                       || (keepMmdShapes
                           && (bool)BlendshapeOptimizerCompat.IsMaybeMmdBlendshape.Invoke(null, new object[] { name })
                           && path == "Body");
            }));
            if (keptIds.Count == blendshapeCount) return;

            var savedWeights = Enumerable.Range(0, blendshapeCount).Select(skin.GetBlendShapeWeight).ToArray();

            var mesh = BlendshapeOptimizerCompat.SkinGetMutableMesh.Invoke(null,
                ReflectionUtils.PadOptionalArgs(BlendshapeOptimizerCompat.SkinGetMutableMesh,
                    new object[] { skin, "Needed to remove blendshapes for blendshape optimizer" })) as Mesh;
            if (mesh == null) throw new Exception("GetMutableMesh returned null");

            // GetMutableMesh returns the same mesh when an earlier pass already made it mutable;
            // kept frames must then be captured before ClearBlendShapes.
            var sameObject = ReferenceEquals(original, mesh);
            var vertexCount = mesh.vertexCount;
            var bufferV = new Vector3[vertexCount];
            var bufferN = new Vector3[vertexCount];
            var bufferT = new Vector3[vertexCount];
            var verts = mesh.vertices;
            var normals = mesh.normals;
            var tangents = mesh.tangents;
            var bakedAny = false;

            var names = new string[blendshapeCount];
            var frameCounts = new int[blendshapeCount];
            var keptFrames = sameObject
                ? new List<(float Weight, Vector3[] V, Vector3[] N, Vector3[] T)>[blendshapeCount]
                : null;
            for (var id = 0; id < blendshapeCount; id++) {
                names[id] = original.GetBlendShapeName(id);
                frameCounts[id] = original.GetBlendShapeFrameCount(id);
                if (!keptIds.Contains(id)) {
                    BakeShape(original, id, frameCounts[id], savedWeights[id], fixInterpolation,
                        verts, normals, tangents, bufferV, bufferN, bufferT, ref bakedAny);
                } else if (sameObject) {
                    keptFrames[id] = new List<(float, Vector3[], Vector3[], Vector3[])>();
                    for (var frame = 0; frame < frameCounts[id]; frame++) {
                        var v = new Vector3[vertexCount];
                        var n = new Vector3[vertexCount];
                        var t = new Vector3[vertexCount];
                        original.GetBlendShapeFrameVertices(id, frame, v, n, t);
                        keptFrames[id].Add((original.GetBlendShapeFrameWeight(id, frame), v, n, t));
                    }
                }
            }

            // From here on only Unity's own mesh calls run, so the skin is never left half-rewritten.
            mesh.ClearBlendShapes();

            for (var id = 0; id < blendshapeCount; id++) {
                string detail;
                if (keptIds.Contains(id)) {
                    detail = $"Keeping BlendShape \"{names[id]}\"\n";
                    if (sameObject) {
                        foreach (var (weight, v, n, t) in keptFrames[id]) {
                            mesh.AddBlendShapeFrame(names[id], weight, v, n, t);
                        }
                    } else {
                        for (var frame = 0; frame < frameCounts[id]; frame++) {
                            var weight = original.GetBlendShapeFrameWeight(id, frame);
                            original.GetBlendShapeFrameVertices(id, frame, bufferV, bufferN, bufferT);
                            mesh.AddBlendShapeFrame(names[id], weight, bufferV, bufferN, bufferT);
                        }
                    }
                } else {
                    detail = $"Baking BlendShape \"{names[id]}\" into mesh at weight " +
                             $"{savedWeights[id]}, as weight is not animated\n";
                }
                logOutput.Append(id != blendshapeCount - 1 ? "├" : "└").Append(detail);
            }

            if (bakedAny) {
                mesh.vertices = verts;
                mesh.normals = normals;
                mesh.tangents = tangents;
            }
            RestoreWeightsAndEyelids(skin, avatar, blendshapeCount, keptIds, savedWeights);
            MarkDirty(mesh);
        }

        /** VRCFury's Dirty() when available; Unity's SetDirty otherwise or if it fails. */
        private static void MarkDirty(Mesh mesh) {
            try {
                if (BlendshapeOptimizerCompat.MeshDirty != null) {
                    BlendshapeOptimizerCompat.MeshDirty.Invoke(null, new object[] { mesh });
                    return;
                }
            } catch (Exception) {
                // Fall through: the mesh is already rewritten and must still be saved.
            }
            EditorUtility.SetDirty(mesh);
        }

        /** The skin-invariant curve scan, bucketed by resolved renderer owner. */
        private static Dictionary<object, List<(string Blendshape, AnimationCurve Curve)>> BuildBlendshapeBindingIndex(
            object builder) {
            var bindingsByTarget = new Dictionary<object, List<(string Blendshape, AnimationCurve Curve)>>();

            void AddCurves(object controller) {
                var curves = (IEnumerable)ReflectionUtils.InvokeUnwrapped(
                    BlendshapeOptimizerCompat.GetBlendshapeCurves, builder, new[] { controller });
                foreach (var entry in curves) {
                    var binding = BlendshapeOptimizerCompat.BindingOf(entry);
                    var curve = BlendshapeOptimizerCompat.CurveOf(entry);
                    var target = ClipCurveCompat.TargetOf(binding);
                    if (target == null || curve == null) continue;
                    var propertyName = ClipCurveCompat.PropertyNameOf(binding);
                    if (propertyName == null || !propertyName.StartsWith("blendShape.")) continue;
                    bindingsByTarget.GetOrAddList(target).Add((propertyName.Substring(11), curve));
                }
            }

            var controllersService = BlendshapeOptimizerCompat.Controllers.GetValue(builder);
            foreach (var manager in (IEnumerable)BlendshapeOptimizerCompat.GetAllUsedControllers
                         .Invoke(controllersService, null)) {
                AddCurves(manager);
            }
            var animatorsService = BlendshapeOptimizerCompat.Animators.GetValue(builder);
            foreach (var pair in (IEnumerable)BlendshapeOptimizerCompat.GetSubControllers
                         .Invoke(animatorsService, null)) {
                AddCurves(BlendshapeOptimizerCompat.ControllerOf(pair));
            }
            return bindingsByTarget;
        }

        private static void RestoreWeightsAndEyelids(SkinnedMeshRenderer skin, VRCAvatarDescriptor avatar,
            int originalCount, HashSet<int> keptIds, float[] savedWeights) {
            var eyelids = avatar.customEyeLookSettings;
            var newId = 0;
            for (var id = 0; id < originalCount; id++) {
                if (!keptIds.Contains(id)) continue;
                skin.SetBlendShapeWeight(newId, savedWeights[id]);
                if (eyelids.eyelidsSkinnedMesh == skin) {
                    for (var i = 0; i < eyelids.eyelidsBlendshapes.Length; i++) {
                        if (eyelids.eyelidsBlendshapes[i] != id) continue;
                        eyelids.eyelidsBlendshapes[i] = newId;
                        EditorUtility.SetDirty(avatar);
                    }
                }
                newId++;
            }
        }

        /**
         * SavedBlendshape.BakeTo, accumulating into the shared arrays instead of round-tripping
         * the mesh per shape.
         */
        private static void BakeShape(
            Mesh originalMesh, int id, int frameCount, float weight100, bool fix,
            Vector3[] verts, Vector3[] normals, Vector4[] tangents,
            Vector3[] bufferV, Vector3[] bufferN, Vector3[] bufferT,
            ref bool bakedAny
        ) {
            if (frameCount == 0 || weight100 == 0) return;

            var lastFrameWeight = originalMesh.GetBlendShapeFrameWeight(id, frameCount - 1);
            if (frameCount == 1 || weight100 < 0 || weight100 >= lastFrameWeight) {
                originalMesh.GetBlendShapeFrameVertices(id, frameCount - 1, bufferV, bufferN, bufferT);
                Accumulate(verts, normals, tangents, bufferV, bufferN, bufferT, weight100);
            } else {
                // Fixed: the first frame whose weight reaches the target (exists, as weight100 is
                // below the last frame's). Stock compares against the frame COUNT instead, and
                // throws when the weight exceeds it.
                var beforeFrame = fix
                    ? Enumerable.Range(0, frameCount)
                        .First(frame => weight100 <= originalMesh.GetBlendShapeFrameWeight(id, frame))
                    : Enumerable.Range(0, frameCount).First(frame => frame == frameCount || weight100 <= frameCount);
                if (beforeFrame == 0) {
                    var fw = originalMesh.GetBlendShapeFrameWeight(id, 0);
                    originalMesh.GetBlendShapeFrameVertices(id, 0, bufferV, bufferN, bufferT);
                    Accumulate(verts, normals, tangents, bufferV, bufferN, bufferT,
                        weight100 / fw * (fix ? 100f : 1f));
                } else {
                    var fw1 = originalMesh.GetBlendShapeFrameWeight(id, beforeFrame - 1);
                    var fw2 = originalMesh.GetBlendShapeFrameWeight(id, beforeFrame);
                    var fraction = (weight100 - fw1) / (fw2 - fw1);
                    var v1 = new Vector3[verts.Length];
                    var n1 = new Vector3[normals.Length];
                    var t1 = new Vector3[verts.Length];
                    originalMesh.GetBlendShapeFrameVertices(id, beforeFrame - 1, v1, n1, t1);
                    originalMesh.GetBlendShapeFrameVertices(id, beforeFrame, bufferV, bufferN, bufferT);
                    for (var i = 0; i < verts.Length; i++) {
                        bufferV[i] = v1[i] + (bufferV[i] - v1[i]) * fraction;
                        bufferT[i] = t1[i] + (bufferT[i] - t1[i]) * fraction;
                    }
                    for (var i = 0; i < normals.Length; i++) {
                        bufferN[i] = n1[i] + (bufferN[i] - n1[i]) * fraction;
                    }
                    Accumulate(verts, normals, tangents, bufferV, bufferN, bufferT, 100);
                }
            }
            bakedAny = true;
        }

        private static void Accumulate(Vector3[] verts, Vector3[] normals, Vector4[] tangents,
            Vector3[] dv, Vector3[] dn, Vector3[] dt, float weight100) {
            var scale = weight100 / 100;
            for (var i = 0; i < verts.Length && i < dv.Length; i++) {
                verts[i] += dv[i] * scale;
            }
            for (var i = 0; i < normals.Length && i < dn.Length; i++) {
                normals[i] += dn[i] * scale;
            }
            for (var i = 0; i < tangents.Length && i < dt.Length; i++) {
                var d = dt[i] * scale;
                tangents[i] += new Vector4(d.x, d.y, d.z, 0);
            }
        }

        /**
         * Mirrors VRCFury's CollectAnimatedBlendshapesForMesh. Bindings match by resolved target
         * object (VFBinding.target), as VRCFury compares, not by path string.
         */
        private static HashSet<string> CollectAnimatedBlendshapesForMesh(SkinnedMeshRenderer skin, object owner,
            Dictionary<object, List<(string Blendshape, AnimationCurve Curve)>> bindingsByTarget,
            VRCAvatarDescriptor avatar) {
            var animated = new HashSet<string>();
            var mesh = skin.sharedMesh;
            if (owner != null && bindingsByTarget.TryGetValue(owner, out var bindings)) {
                foreach (var (blendshape, curve) in bindings) {
                    var index = mesh != null ? mesh.GetBlendShapeIndex(blendshape) : -1;
                    if (index < 0) continue;
                    var skinDefaultValue = skin.GetBlendShapeWeight(index);
                    if (curve.keys.Any(key => !Mathf.Approximately(key.value, skinDefaultValue))) {
                        animated.Add(blendshape);
                    }
                }
            }

            var eyeLook = avatar.customEyeLookSettings;
            if (eyeLook.eyelidType == VRCAvatarDescriptor.EyelidType.Blendshapes
                && skin == eyeLook.eyelidsSkinnedMesh) {
                foreach (var b in eyeLook.eyelidsBlendshapes) {
                    if (mesh != null && b >= 0 && b < mesh.blendShapeCount) animated.Add(mesh.GetBlendShapeName(b));
                }
            }

            if (skin == avatar.VisemeSkinnedMesh) {
                if (avatar.lipSync == VRC_AvatarDescriptor.LipSyncStyle.JawFlapBlendShape) {
                    animated.Add(avatar.MouthOpenBlendShapeName);
                }
                if (avatar.lipSync == VRC_AvatarDescriptor.LipSyncStyle.VisemeBlendShape) {
                    foreach (var b in avatar.VisemeBlendShapes) animated.Add(b);
                }
            }

#if VRCSDK_HAS_FACE_TRACKING
            if (BlendshapeOptimizerCompat.StockKeepsFaceTrackingBlendshapes) {
                animated.UnionWith(GetFaceTrackingBlendshapeNames(skin, avatar));
            }
#endif
            return animated;
        }

#if VRCSDK_HAS_FACE_TRACKING
        /**
         * Mirrors VRCFury's GetFaceTrackingBlendshapeNames: blendshapes driven by the descriptor's
         * face tracking (blend sets, viseme sets, blendshape-targeting parameter behaviours).
         */
        internal static IEnumerable<string> GetFaceTrackingBlendshapeNames(SkinnedMeshRenderer skin,
            VRCAvatarDescriptor avatar) {
            if (!avatar.enableFaceTracking
                || avatar.faceTrackingMeshes == null
                || !avatar.faceTrackingMeshes.Contains(skin)) yield break;

            if (avatar.faceTrackingBlendshapesSetList != null) {
                foreach (var set in avatar.faceTrackingBlendshapesSetList) {
                    if (set == null) continue;
                    foreach (var name in NonEmpty(set.faceTrackingBlendshapeNames)) yield return name;
                    foreach (var name in NonEmpty(set.visemeBlendshapeNames)) yield return name;
                }
            }

            if (avatar.faceTrackingParameterBehaviors != null) {
                foreach (var behavior in avatar.faceTrackingParameterBehaviors) {
                    if (behavior == null) continue;
                    if (behavior.targetMode != VRCAvatarDescriptor.ParameterBehaviorTargetMode.ApplyToBlendshape
                        && behavior.targetMode != VRCAvatarDescriptor.ParameterBehaviorTargetMode.LimitBlendshapeMax
                        && behavior.targetMode != VRCAvatarDescriptor.ParameterBehaviorTargetMode.LimitBlendshapeMin) {
                        continue;
                    }
                    if (!string.IsNullOrEmpty(behavior.targetBlendshapeName)) {
                        yield return behavior.targetBlendshapeName;
                    }
                }
            }
        }

        private static IEnumerable<string> NonEmpty(string[] names) {
            return names == null ? Enumerable.Empty<string>() : names.Where(name => !string.IsNullOrEmpty(name));
        }
#endif
    }
}
