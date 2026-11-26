using HarmonyLib;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace FuryPlusPlus {
    /**
     * Makes VRCFury's layer-to-blendtree optimizer consider ALL FX layers, not only its own.
     * LayerToTreeService widens scope exactly when a DirectTreeOptimizer feature is present,
     * so the pass adds one to the BUILD CLONE before VRCFury's main build (-15000 < -10000);
     * VRCFury then runs its own conversion guards per layer. Nothing persists on the source avatar.
     */
    internal sealed class FullScopeDbtModule : Module<FullScopeDbtModule> {
        internal override string Id => "fullScopeDbt";
        internal override string DisplayName => "Optimize user FX layers into blendtrees";
        internal override ModuleKind Kind => ModuleKind.Quality;
        internal override string SettingsGroup => "Animator layers";
        internal override string Description =>
            "Extends VRCFury's layer-to-blendtree pass to hand-authored FX layers (same effect " +
            "as adding its Direct Tree Optimizer component). Layers failing any of VRCFury's " +
            "safety checks stay untouched.";

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            AvatarPipelineCompat.DemandFullScopeDbt();
        }

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) {
            return analysis?.FxLayers > 1
                ? ($"{analysis.Value.FxLayers} FX layers → blendtree",
                    "Eligible toggle layers merge into a single direct-blendtree layer; " +
                    "the exact count depends on per-layer eligibility.")
                : ((string, string)?)null;
        }
    }

    internal class FullScopeDbtPass : GuardedPreprocessorPass {
        public override int callbackOrder => -15000;

        protected override Module GatingModule => FullScopeDbtModule.Instance;

        protected override bool Run(GameObject avatarObject) {
            if (avatarObject.GetComponent<VRCAvatarDescriptor>() == null) return true;
            // Only widen scope where VRCFury already runs; never turn an avatar into a VRCFury build.
            if (!AvatarPipelineCompat.HasVrcfuryComponent(avatarObject)) return true;
            if (AvatarPipelineCompat.HasDirectTreeOptimizer(avatarObject)) return true;

            AvatarPipelineCompat.AddDirectTreeOptimizer(avatarObject);
            Log.Info("Full-scope DBT: injected DirectTreeOptimizer — user FX layers are now " +
                     "eligible for blendtree conversion this build.");
            return true;
        }
    }
}
