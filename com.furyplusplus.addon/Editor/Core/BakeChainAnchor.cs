using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEditor;
using UnityEngine;

namespace FuryPlusPlus {
    /**
     * Shared anchor on VRCBuildPipelineCallbacks.OnPreprocessAvatar, the one call that runs the
     * whole NDMF+VRCFury preprocessor chain. The outermost eligible call fingerprints the avatar
     * once and hands that to the registered participants in registration order. A participant
     * returning true from OnChainStart has replayed the avatar: the chain is skipped and no
     * success callback fires. Priority.First runs before VRCFury's own prefix on the method.
     */
    internal static class BakeChainAnchor {
        internal sealed class ChainContext {
            internal GameObject Avatar;
            internal BakeFingerprint.Result Fingerprint;
            /** Snapshot key; telemetry appends ".chain". */
            internal string Key;
            /** Set just before OnChainSuccess. */
            internal double ChainSeconds;
        }

        internal abstract class Participant {
            /** Read once per chain, in the prefix. */
            internal abstract bool Enabled { get; }

            /** Return true after replaying the avatar: the chain is skipped. */
            internal virtual bool OnChainStart(ChainContext context) => false;

            /** The chain threw nothing and returned true. */
            internal virtual void OnChainSuccess(ChainContext context) { }

            internal virtual void OnPlayModeChanged(PlayModeStateChange state) { }
        }

        private sealed class ChainState {
            internal ChainContext Context;
            internal List<Participant> Active;
            internal System.Diagnostics.Stopwatch Timer;
        }

        private static readonly List<Participant> Participants = new List<Participant>();
        /** Avatars already fingerprinted this play session, mirroring NDMF's and VRCFury's dedup. */
        private static readonly HashSet<int> ChainSeen = new HashSet<int>();
        private static bool installed;
        private static int chainDepth;
        /** Non-null only inside an outermost eligible call. */
        private static ChainState state;

        /** Inside any preprocess chain, eligible or not. */
        internal static bool InChain => chainDepth > 0;

        /** Every outermost preprocess call, before any eligibility check: per-bake state resets here. */
        internal static event Action OuterChainStarting;

        /** Idempotent; every consuming module calls it from Install (fail-closed). */
        internal static void EnsureInstalled(Harmony harmony) {
            if (installed) return;
            AvatarPipelineCompat.DemandVrcfuryTestMarker();
            UploadCompat.DemandCore();
            NdmfCompat.EnsureResolved();
            var onPreprocess = ReflectionUtils.Demand(PreprocessChainCompat.OnPreprocessAvatar,
                "VRCBuildPipelineCallbacks.OnPreprocessAvatar(GameObject)");
            harmony.Patch(onPreprocess,
                prefix: new HarmonyMethod(typeof(BakeChainAnchor), nameof(ChainPrefix)) { priority = Priority.First },
                finalizer: new HarmonyMethod(typeof(BakeChainAnchor), nameof(ChainFinalizer)) { priority = Priority.First });
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            installed = true;
        }

        /** Call after EnsureInstalled. Registration order is dispatch order. */
        internal static void Register(Participant participant) {
            if (!Participants.Contains(participant)) Participants.Add(participant);
        }

        /** Bootstrap removed every patch; the next EnsureInstalled patches again. */
        internal static void NotifyUnpatched() {
            installed = false;
            Participants.Clear();
            state = null;
            chainDepth = 0;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange stateChange) {
            if (stateChange == PlayModeStateChange.ExitingPlayMode
                || stateChange == PlayModeStateChange.EnteredEditMode) {
                ChainSeen.Clear();
                chainDepth = 0;
                state = null;
            }
            foreach (var participant in Participants) {
                try {
                    participant.OnPlayModeChanged(stateChange);
                } catch {
                    // session bookkeeping only
                }
            }
        }

        private static bool ChainPrefix(GameObject __0, ref bool __result) {
            if (chainDepth++ != 0) return true;
            state = null;
            try {
                OuterChainStarting?.Invoke();
            } catch {
                // per-bake bookkeeping only
            }
            var active = Participants.FindAll(participant => participant.Enabled);
            if (active.Count == 0 || !Application.isPlaying) return true;

            try {
                // Never touch a maybe-upload: a resolution failure assumes uploading.
                if (UploadCompat.IsActuallyUploading(assumeOnFailure: true)) return true;
                var avatar = __0;
                // Skip avatars VRCFury already processed, replayed avatars (their NDMF tag lasts
                // until a domain reload) and repeat calls, which must not overwrite the fingerprint.
                if (avatar == null || AvatarPipelineCompat.VrcfuryRanOn(avatar)
                    || NdmfCompat.IsMarkedProcessed(avatar)
                    || !ChainSeen.Add(avatar.GetInstanceID())) {
                    return true;
                }

                var context = new ChainContext {
                    Avatar = avatar,
                    Fingerprint = BakeFingerprint.Compute(avatar, "chain-"),
                    Key = BakeFingerprint.AvatarKey(avatar),
                };
                foreach (var participant in active) {
                    try {
                        if (participant.OnChainStart(context)) {
                            __result = true;
                            return false;
                        }
                    } catch (Exception e) {
                        Log.Warn("Bake cache chain participant skipped: " + e.Message);
                    }
                }
                state = new ChainState {
                    Context = context,
                    Active = active,
                    Timer = System.Diagnostics.Stopwatch.StartNew(),
                };
                return true;
            } catch (Exception e) {
                Log.Warn("Bake cache chain anchor skipped: " + e.Message);
                return true;
            }
        }

        private static Exception ChainFinalizer(Exception __exception, bool __result) {
            if (chainDepth > 0) chainDepth--;
            if (chainDepth != 0) return __exception;
            var finished = state;
            state = null;
            // Only a successful chain is a cache candidate, for telemetry and snapshot alike.
            if (finished == null || __exception != null || !__result) return __exception;

            finished.Context.ChainSeconds = finished.Timer.Elapsed.TotalSeconds;
            foreach (var participant in finished.Active) {
                try {
                    participant.OnChainSuccess(finished.Context);
                } catch (Exception e) {
                    Log.Warn("Bake cache chain participant failed at chain end: " + e.Message);
                }
            }
            BakeFingerprint.DumpParity(finished.Context.Avatar, "parity-fresh.txt");
            return __exception;
        }
    }
}
