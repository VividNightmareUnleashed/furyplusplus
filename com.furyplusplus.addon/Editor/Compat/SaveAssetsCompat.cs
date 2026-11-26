using System.Reflection;

namespace FuryPlusPlus {
    /** VRCFury's asset-saving surface, for the play-mode no-disk-save module. */
    internal static class SaveAssetsCompat {
        private static bool resolved;

        internal static MethodInfo SaveAssetsRunTransaction { get; private set; }
        internal static MethodInfo SaveAsset2 { get; private set; }
        internal static MethodInfo SaveAsset3 { get; private set; }
        internal static MethodInfo AttachAsset { get; private set; }
        internal static MethodInfo Finish { get; private set; }
        internal static MethodInfo FactoryPrune { get; private set; }

        internal static void DemandNoDiskSave() {
            if (!resolved) {
                resolved = true;
                SaveAssetsRunTransaction = ReflectionUtils.FindUniqueMethod(
                    ReflectionUtils.FindType("VF.Service.SaveAssetsService"), "Run",
                    method => method.ReturnType == typeof(void) && method.GetParameters().Length == 1);
                var assetDbType = ReflectionUtils.FindType("VF.Utils.VRCFuryAssetDatabase");
                SaveAsset2 = ReflectionUtils.FindUniqueMethod(
                    assetDbType, "SaveAsset", method => method.GetParameters().Length == 2);
                SaveAsset3 = ReflectionUtils.FindUniqueMethod(
                    assetDbType, "SaveAsset", method => method.GetParameters().Length == 3);
                AttachAsset = ReflectionUtils.FindUniqueMethod(
                    assetDbType, "AttachAsset", method => method.GetParameters().Length == 2);
                Finish = ReflectionUtils.FindNoArgVoid(
                    ReflectionUtils.FindType("VF.Utils.SaveAssetsSession"), "Finish");
                FactoryPrune = ReflectionUtils.FindNoArgVoid(
                    ReflectionUtils.FindType("VF.Utils.VrcfObjectFactory"), "Prune");
            }
            ReflectionUtils.Demand(SaveAssetsRunTransaction, "SaveAssetsService.Run(IEnumerable<VFAvatarController>)");
            ReflectionUtils.Demand(SaveAsset2, "VRCFuryAssetDatabase.SaveAsset(obj, fullPath)");
            ReflectionUtils.Demand(SaveAsset3, "VRCFuryAssetDatabase.SaveAsset(obj, dir, filename)");
            ReflectionUtils.Demand(AttachAsset, "VRCFuryAssetDatabase.AttachAsset(obj, parent)");
            ReflectionUtils.Demand(Finish, "SaveAssetsSession.Finish()");
            ReflectionUtils.Demand(FactoryPrune, "VrcfObjectFactory.Prune()");
        }
    }
}
