using HarmonyLib;

namespace FuryPlusPlus {
    /** Times every VRCFury action on every bake; detailed profiling adds VRCFury's hottest methods. */
    internal sealed class ProfilingModule : Module<ProfilingModule> {

        internal override string Id => "profiling";
        internal override string DisplayName => "Bake profiler";
        internal override ModuleKind Kind => ModuleKind.Cosmetic;
        internal override string SettingsGroup => "Editor visuals";
        internal override string Description =>
            "Logs a per-phase timing report after every VRCFury bake. " +
            "Detailed profiling (below) additionally times VRCFury's hottest internals.";

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            ProfilePatches.Install(harmony, compat);
        }
    }
}
