using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * The SDK preprocess entry (fail-closed: callers Demand it) and the NDMF plugin inventory the
     * bake-cache fingerprint reads (fail-soft: NDMF may be absent).
     */
    internal static class PreprocessChainCompat {
        private static string ndmfPluginInventory;

        /**
         * static bool VRCBuildPipelineCallbacks.OnPreprocessAvatar(GameObject). Every bake initiator
         * funnels through it (SDK upload, NDMF apply-on-play, VRCFury's PlayModeTrigger, Av3Emu),
         * and VRCFury patches it too (RunPreprocessorsOnlyOncePatch). Looked up on each read.
         */
        internal static MethodInfo OnPreprocessAvatar => ReflectionUtils.FindMethodWithSignature(
            ReflectionUtils.FindType("VRC.SDKBase.Editor.BuildPipeline.VRCBuildPipelineCallbacks"),
            "OnPreprocessAvatar", typeof(bool), typeof(GameObject));

        /**
         * Sorted "type:version:mvid" list of NDMF plugins. They register through [ExportsPlugin],
         * not as SDK callbacks, and the MVID pins the build (assembly versions are often 0.0.0).
         * Cached per domain load; empty without NDMF.
         */
        internal static string DescribeNdmfPlugins() {
            if (ndmfPluginInventory != null) return ndmfPluginInventory;
            var entries = new SortedSet<string>(StringComparer.Ordinal);
            var attributeType = ReflectionUtils.FindType("nadena.dev.ndmf.ExportsPlugin");
            var pluginTypeProperty = attributeType?.GetProperty("PluginType", BindingFlags.Instance | BindingFlags.Public);
            if (pluginTypeProperty != null) {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) {
                    object[] attributes;
                    try {
                        attributes = assembly.GetCustomAttributes(attributeType, false);
                    } catch {
                        continue; // dynamic assemblies can refuse attribute reads
                    }
                    foreach (var attribute in attributes) {
                        if (!(pluginTypeProperty.GetValue(attribute) is Type pluginType)) continue;
                        entries.Add(pluginType.FullName
                                    + ":" + pluginType.Assembly.GetName().Version
                                    + ":" + pluginType.Assembly.ManifestModule.ModuleVersionId);
                    }
                }
            }
            return ndmfPluginInventory = string.Join(",", entries);
        }
    }
}
