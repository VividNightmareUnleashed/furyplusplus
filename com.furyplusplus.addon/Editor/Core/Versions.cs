using System;
using System.Reflection;
using UnityEditor.PackageManager;

namespace FuryPlusPlus {
    internal static class Versions {
        /** Oldest supported VRCFury release. Keep in step with vpmDependencies in package.json. */
        internal const string MinimumVrcfury = "1.1427.0";

        /** Newest VRCFury release this Fury++ release was validated against. */
        internal const string TestedVrcfury = "1.1504.0";

        private static string furyPlusPlus;

        internal static string FuryPlusPlus => furyPlusPlus ?? (furyPlusPlus = PackageVersion(typeof(Versions).Assembly));

        /** Version of the package that contains the assembly, or "unknown". */
        internal static string PackageVersion(Assembly assembly) {
            try {
                return PackageInfo.FindForAssembly(assembly)?.version ?? "unknown";
            } catch {
                return "unknown";
            }
        }

        /** Parses a stable three-part release such as "1.4.0". Prereleases and other forms fail. */
        internal static bool TryParse(string value, out Version version) {
            version = null;
            return value != null && value.Length <= 32 && Version.TryParse(value, out version)
                   && version.Build >= 0 && version.Revision == -1 && version.ToString(3) == value;
        }
    }
}
