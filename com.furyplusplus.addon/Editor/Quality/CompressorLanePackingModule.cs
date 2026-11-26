using HarmonyLib;

namespace FuryPlusPlus {
    /**
     * When the compressor produces more bool batches than number batches, the trailing bools
     * move into the already-paid-for idle int slots (drivers copy bools into int slots
     * losslessly), cutting batches per sync. The geometry lives in CompressorScope.
     */
    internal sealed class CompressorLanePackingModule : Module<CompressorLanePackingModule> {
        internal override string Id => "compressorLanePacking";
        internal override string DisplayName => "Compressor: pack bools into idle int lanes";
        internal override ModuleKind Kind => ModuleKind.Quality;
        internal override string SettingsGroup => "Parameter compressor (sync bits)";
        internal override string Description =>
            "When the parameter compressor engages (over 256 sync bits), trailing bools ride " +
            "the already-paid-for idle int lanes, cutting batches per sync. If you also upload " +
            "a Quest version of the same avatar, FuryPlusPlus must be installed with the same " +
            "settings for that upload too (the build fails closed if it detects a mismatch).";

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            CompressorScope.EnsureInstalled(harmony);
        }

        internal override string ReportStats() => CompressorScope.LanePackingStats;
        internal override void ResetStats() => CompressorScope.ResetStats();

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) {
            var before = CompressorScope.ReportedStockBatches;
            var after = CompressorScope.ReportedPackedBatches;
            return before > after && after > 0
                ? ($"sync rounds {before} → {after} last bake", CompressorScope.LanePackingStats)
                : ((string, string)?)null;
        }
    }
}
