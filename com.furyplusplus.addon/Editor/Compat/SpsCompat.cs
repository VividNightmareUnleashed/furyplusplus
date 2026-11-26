using System.Reflection;
using UnityEngine;

namespace FuryPlusPlus {
    /** Reflected haptics surfaces shared by SPS speed patches. */
    internal static class SpsCompat {
        private static bool resolved;

        internal static MethodInfo HasDpsOrTpsMaterial { get; private set; }

        internal static void DemandMaterialProbe() {
            if (!resolved) {
                resolved = true;
                // VRCFury 1.1443.0 moved the unchanged probe from TpsConfigurer to TpsUtils.
                HasDpsOrTpsMaterial = FindProbe("VF.Builder.Haptics.TpsUtils")
                                      ?? FindProbe("VF.Builder.Haptics.TpsConfigurer");
            }
            ReflectionUtils.Demand(HasDpsOrTpsMaterial, "TpsUtils.HasDpsOrTpsMaterial(Renderer)");
        }

        private static MethodInfo FindProbe(string typeName) {
            return ReflectionUtils.FindMethodWithSignature(
                ReflectionUtils.FindType(typeName), "HasDpsOrTpsMaterial", typeof(bool), typeof(Renderer));
        }
    }
}
