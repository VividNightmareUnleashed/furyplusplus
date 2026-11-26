using System.Collections.Generic;
using System.Linq;
using UnityEditor.Animations;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace FuryPlusPlus {
    /**
     * Per-avatar projections for the settings window, computed with the passes' own classifiers
     * against the UNBAKED avatar (estimates: VRCFury adds parameters and layers at bake).
     * Each estimator is exception-isolated and reports -1 on failure.
     */
    internal static class Estimators {
        internal struct Result {
            internal int SyncedBits;
            internal int MaxBits;
            internal int StrippableParams;
            internal int StrippableBits;
            internal int NarrowableInts;
            internal int FxLayers;
        }

        internal static Result Analyze(VRCAvatarDescriptor descriptor) {
            var result = new Result {
                SyncedBits = -1, MaxBits = 256, StrippableParams = -1, StrippableBits = -1,
                NarrowableInts = -1, FxLayers = -1
            };

            ParamUsageIndex index = null;
            try {
                index = ParamUsageIndex.Build(descriptor);
            } catch { }

            try {
                var paramsAsset = descriptor.expressionParameters;
                if (paramsAsset != null && paramsAsset.parameters != null) {
                    result.SyncedBits = paramsAsset.CalcTotalCost();
                    if (index != null) {
                        var keepDynamics = StripUnusedParamsModule.Instance
                            .IsOn(StripUnusedParamsModule.KeepDynamicsParams);
                        var keepGlobs = StripUnusedParamsModule.CurrentKeepGlobs();
                        var strippable = paramsAsset.parameters
                            .Where(parameter => StripUnusedParamsPass.Classify(parameter, index, keepDynamics, keepGlobs)
                                                == StripUnusedParamsPass.KeepReason.None)
                            .ToList();
                        result.StrippableParams = strippable.Count;
                        result.StrippableBits = strippable.Sum(parameter => ParameterEncoding.BitCost(parameter));

                        // The strip runs first, so narrowing only sees the remainder.
                        var strippedNames = new HashSet<string>(strippable.Select(parameter => parameter.name));
                        result.NarrowableInts = paramsAsset.parameters.Count(parameter =>
                            parameter != null
                            && !strippedNames.Contains(parameter.name)
                            && NarrowIntParamsPass.Classify(parameter, index, keepGlobs)
                               == NarrowIntParamsPass.Verdict.Eligible);
                    }
                }
            } catch { }

            try {
                var fx = descriptor.baseAnimationLayers
                    .FirstOrDefault(layer => layer.type == VRCAvatarDescriptor.AnimLayerType.FX);
                if (fx.animatorController is AnimatorController fxController) {
                    result.FxLayers = fxController.layers.Length;
                }
            } catch { }

            return result;
        }
    }
}
