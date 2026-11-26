using NUnit.Framework;

namespace FuryPlusPlus.Tests.Editor {
    public class OnlineChecksTests {
        private const string List = @"{
            ""schemaVersion"": 1,
            ""blocked"": [
                { ""vrcfuryFrom"": ""1.1510.0"", ""vrcfuryBefore"": ""1.1512.0"", ""furyPlusPlusBefore"": ""1.4.1"", ""reason"": ""Broken toggles."" },
                { ""vrcfuryFrom"": ""1.1600.0"", ""reason"": ""Everything from here."" }
            ]
        }";

        [Test]
        public void BlocksOnlyInsideBothRanges() {
            Assert.That(Blocklist.TryParse(List, out var list), Is.True);
            Assert.That(list.ReasonFor("1.4.0", "1.1509.0"), Is.Null);
            Assert.That(list.ReasonFor("1.4.0", "1.1510.0"), Is.EqualTo("Broken toggles."));
            Assert.That(list.ReasonFor("1.4.0", "1.1511.0"), Is.EqualTo("Broken toggles."));
            Assert.That(list.ReasonFor("1.4.0", "1.1512.0"), Is.Null);
            Assert.That(list.ReasonFor("1.4.1", "1.1510.0"), Is.Null, "fixed in 1.4.1");
            Assert.That(list.ReasonFor("9.0.0", "1.1700.0"), Is.EqualTo("Everything from here."), "open bounds");
        }

        [Test]
        public void UnparseableVersionsAreNeverBlocked() {
            Assert.That(Blocklist.TryParse(List, out var list), Is.True);
            Assert.That(list.ReasonFor("unknown", "1.1510.0"), Is.Null);
            Assert.That(list.ReasonFor("1.4.0", "1.1510.0-beta.1"), Is.Null);
            Assert.That(list.ReasonFor("1.4.0", null), Is.Null);
        }

        [TestCase("")]
        [TestCase("not JSON")]
        [TestCase(@"{ ""schemaVersion"": 2, ""blocked"": [] }")]
        [TestCase(@"{ ""schemaVersion"": 1 }")]
        [TestCase(@"{ ""schemaVersion"": 1, ""blocked"": [ { ""vrcfuryFrom"": ""1.1510"", ""reason"": ""x"" } ] }")]
        [TestCase(@"{ ""schemaVersion"": 1, ""blocked"": [ { ""vrcfuryFrom"": ""1.1510.0"", ""reason"": """" } ] }")]
        [TestCase(@"{ ""schemaVersion"": 1, ""blocked"": [ { ""vrcfuryFrom"": ""1.1510.0"", ""vrcfuryBefore"": ""soon"", ""reason"": ""x"" } ] }")]
        public void RejectsInvalidLists(string json) {
            Assert.That(Blocklist.TryParse(json, out _), Is.False);
        }

        [Test]
        public void EmptyListBlocksNothing() {
            Assert.That(Blocklist.TryParse(@"{ ""schemaVersion"": 1, ""blocked"": [] }", out var list), Is.True);
            Assert.That(list.ReasonFor("1.4.0", "1.1510.0"), Is.Null);
        }

        [Test]
        public void VrcfuryBelowTheMinimumIsBlocked() {
            Assert.That(Blocklist.TryParse(@"{ ""schemaVersion"": 1, ""blocked"": [] }", out var list), Is.True);
            Assert.That(VrcfuryCompat.BlockReasonFor("1.1426.0", list), Does.Contain(Versions.MinimumVrcfury));
            Assert.That(VrcfuryCompat.BlockReasonFor(Versions.MinimumVrcfury, list), Is.Null);
        }

        [Test]
        public void FindsTheNewestStableRelease() {
            const string listing = @"{ ""packages"": { ""com.furyplusplus.addon"": { ""versions"": {
                ""1.3.6"": {}, ""1.4.0"": {}, ""1.4.2"": {}, ""1.5.0-beta.1"": {}, ""1.4.1"": {} } } } }";
            Assert.That(OnlineChecks.FindNewerRelease(listing, "1.3.6"), Is.EqualTo("1.4.2"));
            Assert.That(OnlineChecks.FindNewerRelease(listing, "1.4.2"), Is.Null);
            Assert.That(OnlineChecks.FindNewerRelease(listing, "2.0.0"), Is.Null);
            Assert.That(OnlineChecks.FindNewerRelease(listing, "unknown"), Is.Null);
        }
    }
}
