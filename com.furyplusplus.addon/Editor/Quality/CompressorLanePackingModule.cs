using HarmonyLib;

namespace FuryPlusPlus {
    /**
     * When the compressor produces more bool batches than number batches, the trailing bools
     * move into the already-paid-for idle int slots (drivers copy bools into int slots
     * losslessly), cutting batches per sync. The geometry lives in CompressorScope.
     */
    internal sealed class CompressorLanePackingModule : Module<CompressorLanePackingModule> {
        internal override string Id => "compressorLanePacking";
        internal override string DisplayName => "Pack bools into spare int slots";
        internal override ModuleKind Kind => ModuleKind.Quality;
        internal override string SettingsGroup => "Parameter compressor (sync bits)";
        internal override string Description =>
            "When the compressor engages (over 256 sync bits), leftover bools ride in int slots " +
            "that already sync, so each sync needs fewer batches. Android/Quest uploads of the " +
            "same avatar need Fury++ with the same settings.";
        internal override string Details =>
            "The build stops with an error if it finds that the PC and Android/Quest settings " +
            "differ.";

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            CompressorScope.EnsureInstalled(harmony);
        }

        internal override string ReportStats() => CompressorScope.LanePackingStats;
        internal override void ResetStats() => CompressorScope.ResetStats();

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) {
            var before = CompressorScope.ReportedStockBatches;
            var after = CompressorScope.ReportedPackedBatches;
            return before > after && after > 0
                ? ($"batches per sync {before} → {after} last bake", CompressorScope.LanePackingStats)
                : ((string, string)?)null;
        }
    }
}
