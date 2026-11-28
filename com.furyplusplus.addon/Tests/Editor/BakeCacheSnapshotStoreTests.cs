using NUnit.Framework;
using UnityEngine;

namespace FuryPlusPlus.Tests.Editor {
    public class BakeCacheSnapshotStoreTests {
        private static BakeCacheSnapshotStore.SnapshotMeta MatchingMeta() {
            return new BakeCacheSnapshotStore.SnapshotMeta {
                formatVersion = BakeCacheSnapshotStore.SnapshotFormatVersion,
                hierarchyHash = "H",
                assetsHash = "A",
                configHash = "C",
                generatedHash = "G",
                vrcfuryVersion = "1.1363.0",
                vrcfuryMvid = "MVID",
                chainSeconds = 27.3,
            };
        }

        private static BakeFingerprint.Result MatchingLive() {
            return new BakeFingerprint.Result {
                HierarchyHash = "H",
                AssetsHash = "A",
                ConfigHash = "C",
                GeneratedHash = "G",
            };
        }

        private static bool Compatible(BakeCacheSnapshotStore.SnapshotMeta meta,
            BakeFingerprint.Result live) {
            return BakeCacheSnapshotStore.IsCompatible(meta, live, "1.1363.0", "MVID");
        }

        [Test]
        public void AcceptsExactMatch() {
            Assert.That(Compatible(MatchingMeta(), MatchingLive()), Is.True);
        }

        [Test]
        public void RejectsNullOrEmpty() {
            Assert.That(Compatible(null, MatchingLive()), Is.False);
            Assert.That(BakeCacheSnapshotStore.IsCompatible(
                MatchingMeta(), null, "1.1363.0", "MVID"), Is.False);
            var meta = MatchingMeta();
            meta.hierarchyHash = "";
            Assert.That(Compatible(meta, MatchingLive()), Is.False);
        }

        [Test]
        public void RejectsFormatVersionMismatch() {
            var meta = MatchingMeta();
            meta.formatVersion++;
            Assert.That(Compatible(meta, MatchingLive()), Is.False,
                "a format bump must invalidate every existing snapshot");
        }

        [Test]
        public void RejectsEveryHashMismatch() {
            foreach (var flip in new[] { "hierarchy", "assets", "config", "generated" }) {
                var live = MatchingLive();
                switch (flip) {
                    case "hierarchy": live.HierarchyHash = "X"; break;
                    case "assets": live.AssetsHash = "X"; break;
                    case "config": live.ConfigHash = "X"; break;
                    case "generated": live.GeneratedHash = "X"; break;
                }
                Assert.That(Compatible(MatchingMeta(), live), Is.False, flip);
            }
        }

        [Test]
        public void RejectsVrcfuryDrift() {
            Assert.That(BakeCacheSnapshotStore.IsCompatible(
                MatchingMeta(), MatchingLive(), "1.1364.0", "MVID"), Is.False);
            Assert.That(BakeCacheSnapshotStore.IsCompatible(
                MatchingMeta(), MatchingLive(), "1.1363.0", "OTHER"), Is.False);
        }

        [Test]
        public void SidecarJsonRoundTrips() {
            var json = JsonUtility.ToJson(MatchingMeta());
            var back = JsonUtility.FromJson<BakeCacheSnapshotStore.SnapshotMeta>(json);
            Assert.That(Compatible(back, MatchingLive()), Is.True);
            Assert.That(back.chainSeconds, Is.EqualTo(27.3).Within(1e-9));
        }

        [Test]
        public void SnapshotFolderUsesSanitizedKeys() {
            var key = BakeFingerprint.SanitizeKey("Scene 1__Ava tar!");
            Assert.That(key, Is.EqualTo("Scene_1__Ava_tar_"));
            Assert.That(BakeCacheSnapshotStore.SnapshotFolder(key),
                Is.EqualTo("Packages/com.furyplusplus.bakecache/Snapshots/Scene_1__Ava_tar_"));
        }

        [Test]
        public void TransientPathsAreRecognized() {
            Assert.That(BakeFingerprint.IsTransientPath(
                "Packages/com.vrcfury.temp/Builds/Avatar/FX.controller"), Is.True);
            Assert.That(BakeFingerprint.IsTransientPath(
                "Packages/nadena.dev.ndmf/__Generated/Avatar/_assets/assets.asset"), Is.True);
            Assert.That(BakeFingerprint.IsTransientPath("Assets/Textures/skin.png"), Is.False);
            Assert.That(BakeFingerprint.IsTransientPath(
                "Packages/com.furyplusplus.bakecache/Snapshots/x/container-000.asset"), Is.False);
        }

        /** Unity renumbers [SerializeReference] ids on every clone; VRCFury stores each feature that way. */
        [Test]
        public void ManagedReferenceIdsDoNotChangeTheFingerprint() {
            const string original =
                "{\"content\":{\"rid\":708256541642588222},\"references\":{\"version\":2,\"RefIds\":[" +
                "{\"rid\":708256541642588222,\"type\":{\"class\":\"Toggle\"}}," +
                "{\"rid\":708256541642588230,\"type\":{\"class\":\"State\"}}]},\"unset\":{\"rid\":-2}}";
            var clone = original.Replace("708256541642588222", "708256541642588299")
                .Replace("708256541642588230", "708256541642588301");
            var normalized = BakeFingerprint.NormalizeManagedReferenceIds(original);
            Assert.That(BakeFingerprint.NormalizeManagedReferenceIds(clone), Is.EqualTo(normalized));
            StringAssert.Contains("\"rid\":-2", normalized, "Unity's null marker is not an id");
            StringAssert.DoesNotContain("708256541642588222", normalized);

            // Which field points at which reference still counts.
            var repointed = original.Replace("\"content\":{\"rid\":708256541642588222}",
                "\"content\":{\"rid\":708256541642588230}");
            Assert.That(BakeFingerprint.NormalizeManagedReferenceIds(repointed), Is.Not.EqualTo(normalized));
            Assert.That(BakeFingerprint.NormalizeManagedReferenceIds("{\"m_Enabled\":true}"),
                Is.EqualTo("{\"m_Enabled\":true}"));
        }
    }
}
