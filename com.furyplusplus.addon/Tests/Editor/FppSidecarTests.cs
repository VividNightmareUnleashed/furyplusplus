using System;
using System.IO;
using NUnit.Framework;

namespace FuryPlusPlus.Tests.Editor {
    public sealed class FppSidecarTests {
        private string root;
        private string fppDirectory;
        private string vrcfuryDirectory;

        [SetUp]
        public void SetUp() {
            root = Path.Combine(Path.GetTempPath(), "FuryPlusPlusTests", Guid.NewGuid().ToString("N"));
            fppDirectory = Path.Combine(root, "fpp");
            vrcfuryDirectory = Path.Combine(root, "vrcfury");
            Directory.CreateDirectory(fppDirectory);
            Directory.CreateDirectory(vrcfuryDirectory);
            FppSidecar.SidecarDirectoryOverride = fppDirectory;
            FppSidecar.VrcfuryDesktopDirectoryOverride = vrcfuryDirectory;
        }

        [TearDown]
        public void TearDown() {
            FppSidecar.SidecarDirectoryOverride = null;
            FppSidecar.VrcfuryDesktopDirectoryOverride = null;
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        [TestCase("{\"parameters\":[{\"compressed\":true}]}", true)]
        [TestCase("{ \"parameters\" : [ { \"compressed\" : true } ] }", true)]
        [TestCase("{\"parameters\":[{\"compressed\":false}]}", false)]
        [TestCase("{\"parameters\":[]}", false)]
        // VRCFury after 1.1470.0: plain declarations plus a top-level list of compressed names.
        [TestCase("{\"parameters\":[{\"name\":\"A\",\"valueType\":2}],\"compressed\":[\"A\"],\"saveVersion\":12}", true)]
        [TestCase("{\"parameters\":[{\"name\":\"A\",\"valueType\":2}],\"compressed\":[],\"saveVersion\":13}", false)]
        public void VrcfuryCompressionParserUsesStructuredJson(string json, bool expected) {
            Assert.That(FppSidecar.TryParseVrcfuryCompression(json, out var compressed), Is.True);
            Assert.That(compressed, Is.EqualTo(expected));
        }

        [TestCase("")]
        [TestCase("{}")]
        [TestCase("{\"parameters\":null}")]
        [TestCase("{\"parameters\":[{}]}")]
        [TestCase("{\"parameters\":[{\"compressed\":\"false\"}]}")]
        [TestCase("{\"parameters\":[{\"compressed\":true,\"compressed\":false}]}")]
        [TestCase("not json")]
        [TestCase("{\"compressed\":[\"A\"]}")]
        [TestCase("{\"parameters\":[],\"compressed\":null}")]
        [TestCase("{\"parameters\":[],\"compressed\":[1]}")]
        [TestCase("{\"parameters\":[],\"compressed\":[\"\"]}")]
        public void VrcfuryCompressionParserRejectsUncertainData(string json) {
            Assert.That(FppSidecar.TryParseVrcfuryCompression(json, out _), Is.False);
        }

        [Test]
        public void CorruptFppSidecarFailsClosed() {
            const string blueprintId = "avtr_test";
            File.WriteAllText(Path.Combine(fppDirectory, blueprintId + ".json"), "not json");

            var verified = FppSidecar.VerifyMobileDecision(
                blueprintId, Array.Empty<string>(), out var error);

            Assert.That(verified, Is.False);
            Assert.That(error, Does.Contain("FuryPlusPlus cross-platform sync data"));
        }

        [Test]
        public void CorruptVrcfurySidecarFailsClosed() {
            const string blueprintId = "avtr_test";
            WriteValidFppSidecar(blueprintId);
            File.WriteAllText(Path.Combine(vrcfuryDirectory, blueprintId + ".json"), "not json");

            var verified = FppSidecar.VerifyMobileDecision(
                blueprintId, Array.Empty<string>(), out var error);

            Assert.That(verified, Is.False);
            Assert.That(error, Does.Contain("VRCFury desktop sync data is invalid"));
        }

        [TestCase("../avtr_test")]
        [TestCase("folder/avtr_test")]
        [TestCase("folder\\avtr_test")]
        public void InvalidBlueprintIdFailsClosed(string blueprintId) {
            var verified = FppSidecar.VerifyMobileDecision(
                blueprintId, Array.Empty<string>(), out var error);

            Assert.That(verified, Is.False);
            Assert.That(error, Does.Contain("invalid blueprint ID"));
        }

        [Test]
        public void StockDesktopUploadFailsAMobileBuildThatChangesSync() {
            const string blueprintId = "avtr_test";
            File.WriteAllText(Path.Combine(vrcfuryDirectory, blueprintId + ".json"), "{\"parameters\":[]}");

            var verified = FppSidecar.VerifyMobileDecision(blueprintId, new[] { "Unused" }, out var error);

            Assert.That(verified, Is.False);
            Assert.That(error, Does.Contain("uploaded without FuryPlusPlus").And.Contain("Unused"));
        }

        [Test]
        public void StockDesktopUploadAllowsAMobileBuildThatChangesNothing() {
            const string blueprintId = "avtr_test";
            File.WriteAllText(Path.Combine(vrcfuryDirectory, blueprintId + ".json"), "{\"parameters\":[]}");

            Assert.That(FppSidecar.VerifyMobileDecision(blueprintId, Array.Empty<string>(), out _), Is.True);
        }

        [Test]
        public void NoDesktopUploadOnThisComputerAllowsTheMobileBuild() {
            Assert.That(FppSidecar.VerifyMobileDecision("avtr_test", new[] { "Unused" }, out _), Is.True);
        }

        private void WriteValidFppSidecar(string blueprintId) {
            File.WriteAllText(
                Path.Combine(fppDirectory, blueprintId + ".json"),
                "{\"algorithmVersion\":1,\"strippedParams\":[],\"narrowedParams\":[]}");
        }
    }
}
