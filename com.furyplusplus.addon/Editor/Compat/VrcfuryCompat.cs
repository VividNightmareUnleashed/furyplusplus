using System;
using System.Linq;
using System.Reflection;

namespace FuryPlusPlus {
    /**
     * The installed VRCFury, resolved once per script domain: its version, whether that version
     * is blocked, and the four profiling members every VRCFury release has had. Per-area members
     * live in lazy holders (ArmatureCompat, ...) that resolve on first module use.
     */
    internal sealed class VrcfuryCompat {
        internal const string AvatarsEditorAssemblyName = "VRCFury-Editor-Avatars";
        private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        internal string PackageVersion { get; private set; }
        internal Guid ModuleVersionId { get; private set; }
        internal Assembly AvatarsEditorAssembly { get; private set; }

        internal MethodInfo RunMain { get; private set; }
        internal MethodInfo ActionCall { get; private set; }
        internal MethodInfo ActionGetName { get; private set; }
        internal MethodInfo ActionGetService { get; private set; }

        /** Why optimizations are off for this VRCFury version, or null when they may run. */
        internal string BlockReason { get; private set; }

        /** Cosmetic modules never change output, so they run even on a blocked version. */
        internal bool Allows(Module module) => BlockReason == null || module.Kind == ModuleKind.Cosmetic;

        /** True when VRCFury is newer than the release this Fury++ was validated against. */
        internal bool IsNewerThanTested => CompareToTested() > 0;

        /** True when VRCFury is exactly the release this Fury++ was validated against. */
        internal bool IsTestedVersion => CompareToTested() == 0;

        private int? CompareToTested() =>
            Versions.TryParse(PackageVersion, out var installed)
                ? installed.CompareTo(Version.Parse(Versions.TestedVrcfury))
                : (int?)null;

        internal static Assembly FindAvatarsAssembly() {
            return AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == AvatarsEditorAssemblyName);
        }

        /** Version of the installed VRCFury package, or null when VRCFury is not loaded. */
        internal static string LoadedPackageVersion() {
            var assembly = FindAvatarsAssembly();
            return assembly == null ? null : Versions.PackageVersion(assembly);
        }

        internal static string BlockReasonFor(string vrcfuryVersion, Blocklist blocklist) {
            if (Versions.TryParse(vrcfuryVersion, out var installed)
                && installed < Version.Parse(Versions.MinimumVrcfury)) {
                return $"Fury++ needs VRCFury {Versions.MinimumVrcfury} or newer.";
            }
            return blocklist.ReasonFor(Versions.FuryPlusPlus, vrcfuryVersion);
        }

        internal static bool TryCreate(out VrcfuryCompat compat, out string error) {
            compat = null;
            error = null;
            try {
                var assembly = FindAvatarsAssembly();
                if (assembly == null) {
                    error = AvatarsEditorAssemblyName + " is not loaded";
                    return false;
                }

                var builderType = assembly.GetType("VF.Builder.VRCFuryBuilder", false);
                var actionType = assembly.GetType("VF.Feature.Base.FeatureBuilderAction", false);
                var output = new VrcfuryCompat {
                    AvatarsEditorAssembly = assembly,
                    PackageVersion = Versions.PackageVersion(assembly),
                    ModuleVersionId = assembly.ManifestModule.ModuleVersionId,
                    RunMain = ReflectionUtils.FindUniqueMethod(builderType, "RunMain",
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                        m => m.ReturnType == typeof(void) && m.GetParameters().Length == 1),
                    ActionCall = FindNoArgInstanceMethod(actionType, "Call", typeof(void)),
                    ActionGetName = FindNoArgInstanceMethod(actionType, "GetName", typeof(string)),
                    ActionGetService = FindNoArgInstanceMethod(actionType, "GetService", typeof(object)),
                };
                if (output.RunMain == null || output.ActionCall == null
                    || output.ActionGetName == null || output.ActionGetService == null) {
                    error = "VRCFury profiling targets did not match their expected signatures";
                    return false;
                }
                output.BlockReason = BlockReasonFor(output.PackageVersion, Blocklist.Cached);
                compat = output;
                return true;
            } catch (Exception e) {
                error = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        private static MethodInfo FindNoArgInstanceMethod(Type type, string name, Type returnType) {
            return ReflectionUtils.FindUniqueMethod(type, name, InstanceFlags,
                m => m.ReturnType == returnType && m.GetParameters().Length == 0);
        }
    }
}
