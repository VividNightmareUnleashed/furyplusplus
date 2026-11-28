using System;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * Telemetry only: fingerprints each play-mode bake and logs whether a bake cache would have hit,
     * without replaying anything. Two anchors share one verdict logic so their lines compare:
     * VRCFuryBuilder.RunMain (VRCFury's main build, reached from every initiator) and the whole
     * preprocessor chain via BakeChainAnchor. Only the chain anchor can hit on Modular Avatar
     * avatars: NDMF regenerates its containers with random sub-asset ids before RunMain runs.
     */
    internal sealed class BakeCacheDryRunModule : Module<BakeCacheDryRunModule> {
        internal override string Id => "bakeCacheDryRun";
        internal override string DisplayName => "Log what a bake cache would skip";
        internal override bool Experimental => true;
        internal override ModuleKind Kind => ModuleKind.Speed;
        internal override bool DefaultEnabled => false;
        internal override string SettingsGroup => "Play-mode iteration";
        internal override string Description =>
            "Changes nothing. After each play-mode bake, logs whether a bake cache could have " +
            "skipped it and how much time that would have saved.";
        internal override string Details =>
            "Checks both the whole preprocessor chain (which can hit on Modular Avatar avatars) " +
            "and VRCFury's main build.";

        [Serializable]
        private class CacheRecord {
            public string hierarchyHash;
            public string assetsHash;
            public string configHash;
            public string generatedHash;
            public bool upstreamGenerated;
            public double lastBakeSeconds;
            public int wouldHit;
            public int wouldMiss;
        }

        private static readonly Ledger RunMainLedger = new Ledger("runMain", chainAnchor: false);
        private static readonly Ledger ChainLedger = new Ledger("chain", chainAnchor: true);
        private static readonly ChainTelemetry Telemetry = new ChainTelemetry();
        private static readonly System.Diagnostics.Stopwatch BakeTimer = new System.Diagnostics.Stopwatch();

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            AvatarPipelineCompat.DemandVrcfuryTestMarker();
            UploadCompat.DemandCore();
            VfGameObjectCompat.DemandCore();
            harmony.Patch(ReflectionUtils.Demand(compat.RunMain, "VRCFuryBuilder.RunMain"),
                prefix: new HarmonyMethod(typeof(BakeCacheDryRunModule), nameof(RunMainPrefix)),
                finalizer: new HarmonyMethod(typeof(BakeCacheDryRunModule), nameof(RunMainFinalizer)));
            BakeChainAnchor.EnsureInstalled(harmony);
            BakeChainAnchor.Register(Telemetry);
            BakeChainAnchor.OuterChainStarting -= MarkChainStale;
            BakeChainAnchor.OuterChainStarting += MarkChainStale;
        }

        private static void MarkChainStale() => ChainLedger.MarkStale();

        // Called as VRCFury's build starts. Inside a preprocess chain the chain anchor has already
        // judged this bake; outside one its tally belongs to an earlier bake. The main-build
        // ledger goes stale in RunMainPrefix, which does not depend on prefix order.
        internal override void ResetStats() {
            if (!BakeChainAnchor.InChain) ChainLedger.MarkStale();
        }

        internal override string ReportStats() {
            var runMain = RunMainLedger.Describe();
            var chain = ChainLedger.Describe();
            if (runMain == null) return chain;
            return chain == null ? runMain : runMain + " | " + chain;
        }

        internal override (string Text, string Tooltip)? ReportGain(Estimators.Result? analysis) {
            var (hits, misses) = RunMainLedger.Tally ?? ChainLedger.Tally ?? (0, 0);
            return hits + misses > 0
                ? ($"would skip {hits} of {Count(hits + misses, "bake")}",
                    "How often an incremental bake cache could have skipped the bake.")
                : ((string, string)?)null;
        }

        private static void RunMainPrefix(object __0) {
            RunMainLedger.Abandon();
            RunMainLedger.MarkStale();
            if (!ModuleRegistry.IsOn(Instance) || !Application.isPlaying) return;
            try {
                // Never touch a maybe-upload: a resolution failure assumes uploading.
                if (UploadCompat.IsActuallyUploading(assumeOnFailure: true)) return;
                var avatar = VfGameObjectCompat.Unwrap(__0);
                // A post-bake fingerprint ([VF###] names, regenerated container ids) is garbage.
                if (avatar == null || AvatarPipelineCompat.VrcfuryRanOn(avatar)) return;
                var fingerprint = BakeFingerprint.Compute(avatar, "");
                RunMainLedger.Begin(BakeFingerprint.AvatarKey(avatar), fingerprint, avatar.name);
                BakeTimer.Restart();
            } catch (Exception e) {
                Log.Warn("Bake cache telemetry skipped: " + e.Message);
                RunMainLedger.Abandon();
            }
        }

        private static Exception RunMainFinalizer(Exception __exception) {
            // Only successful bakes become cache candidates.
            if (__exception == null) RunMainLedger.Succeed(BakeTimer.Elapsed.TotalSeconds);
            else RunMainLedger.Abandon();
            return __exception;
        }

        /** One anchor's record file and tallies. */
        private sealed class Ledger {
            private readonly string name;
            private readonly bool chainAnchor;
            private string key;
            private CacheRecord pending;

            internal Ledger(string name, bool chainAnchor) {
                this.name = name;
                this.chainAnchor = chainAnchor;
            }

            /** Tallies from the last bake compared against a previous record. */
            internal (int Hits, int Misses)? Tally { get; private set; }

            /** Tally comes from the current bake; the bake report shows nothing else. */
            private bool evaluatedThisBake;

            internal void MarkStale() => evaluatedThisBake = false;

            internal string Describe() => Tally.HasValue && evaluatedThisBake
                ? $"{name}: wouldHit={Tally.Value.Hits} wouldMiss={Tally.Value.Misses}"
                : null;

            private string RecordPath => Path.Combine(BakeFingerprint.DirPath, key + ".json");

            /** Compare against the previous record, log the verdict, and hold the record until the bake succeeds. */
            internal void Begin(string recordKey, BakeFingerprint.Result fingerprint, string avatarName) {
                pending = null; // a failed earlier bake must never persist under this key
                key = recordKey;
                var record = new CacheRecord {
                    hierarchyHash = fingerprint.HierarchyHash,
                    assetsHash = fingerprint.AssetsHash,
                    configHash = fingerprint.ConfigHash,
                    generatedHash = fingerprint.GeneratedHash,
                    upstreamGenerated = fingerprint.UpstreamGenerated
                };
                CacheRecord previous = null;
                try {
                    var path = RecordPath;
                    if (File.Exists(path)) previous = JsonUtility.FromJson<CacheRecord>(File.ReadAllText(path));
                } catch {
                    // unreadable: treat as a first bake
                }

                var label = chainAnchor ? "dry run, whole-chain anchor" : "dry run";
                // Before the chain, generated references mean an earlier bake leaked state; at
                // RunMain they are expected and content-hashed like any other dependency.
                var note = !fingerprint.UpstreamGenerated
                    ? ""
                    : chainAnchor
                        ? " WARNING: avatar references NDMF/MA-generated assets BEFORE the build chain ran (leaked state)."
                        : " Avatar references NDMF/MA-generated assets (identified by filename, content-hashed).";
                var timing = $"fingerprint took {fingerprint.Milliseconds} ms";

                if (previous == null) {
                    record.wouldMiss = 1;
                    Log.Info($"Bake cache ({label}): first bake recorded for '{avatarName}' ({timing}).{note}");
                    pending = record;
                    return;
                }

                record.wouldHit = previous.wouldHit;
                record.wouldMiss = previous.wouldMiss;
                string missReason = null;
                if (previous.hierarchyHash != record.hierarchyHash) {
                    missReason = "avatar hierarchy/components changed";
                } else if (previous.assetsHash != record.assetsHash) {
                    missReason = "a referenced asset changed";
                } else if (previous.configHash != record.configHash) {
                    missReason = chainAnchor
                        ? "build/addon/plugin configuration changed"
                        : "build/addon configuration changed";
                } else if (previous.generatedHash != record.generatedHash) {
                    missReason = chainAnchor
                        ? "pre-chain generated-asset references changed (leaked state from an earlier bake)"
                        : "an NDMF/MA-generated asset changed (an earlier build tool regenerates it every bake, " +
                          "so a cache anchored at VRCFury cannot hit on this avatar without NDMF-aware integration)";
                }

                string verdict;
                if (missReason == null) {
                    record.wouldHit++;
                    verdict = $"would have HIT for '{avatarName}' — saving ~{previous.lastBakeSeconds:F1}s"
                              + (chainAnchor ? " of the full NDMF+VRCFury chain" : "");
                } else {
                    record.wouldMiss++;
                    verdict = $"would MISS for '{avatarName}' — {missReason}";
                }
                Log.Info($"Bake cache ({label}): {verdict} ({timing}; " +
                         $"tally {record.wouldHit} hit / {record.wouldMiss} miss).{note}");
                Tally = (record.wouldHit, record.wouldMiss);
                evaluatedThisBake = true;
                pending = record;
            }

            internal void Succeed(double bakeSeconds) {
                var record = pending;
                pending = null;
                if (record == null) return;
                record.lastBakeSeconds = bakeSeconds;
                try {
                    Directory.CreateDirectory(BakeFingerprint.DirPath);
                    File.WriteAllText(RecordPath, JsonUtility.ToJson(record, true));
                } catch (Exception e) {
                    Log.Warn("Bake cache telemetry could not persist: " + e.Message);
                }
            }

            internal void Abandon() => pending = null;
        }

        private sealed class ChainTelemetry : BakeChainAnchor.Participant {
            internal override bool Enabled => ModuleRegistry.IsOn(Instance);

            internal override bool OnChainStart(BakeChainAnchor.ChainContext context) {
                ChainLedger.Begin(context.Key + ".chain", context.Fingerprint, context.Avatar.name);
                return false;
            }

            internal override void OnChainSuccess(BakeChainAnchor.ChainContext context) =>
                ChainLedger.Succeed(context.ChainSeconds);
        }
    }
}
