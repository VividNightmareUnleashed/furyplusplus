using System.Linq;
using NUnit.Framework;

namespace FuryPlusPlus.Tests.Editor {
    public class BakeProgressTests {
        // FeatureOrder values where Build, Optimize & fix, Menus and Save assets start.
        private static readonly int?[] Thresholds = { null, 10, 20, 30, 40 };

        [Test]
        public void StepKeyIsTheServiceInEveryProgressMessage() {
            Assert.That(BakeProgress.StepKey("ArmatureLinkService.Apply on Body/Armature (212)"), Is.EqualTo("ArmatureLinkService"));
            Assert.That(BakeProgress.StepKey("ToggleBuilder (118) Skipped (Object no longer exists)"), Is.EqualTo("ToggleBuilder"));
            Assert.That(BakeProgress.StepKey("ToggleBuilder.Apply on Avatar.With.Dots (3)"), Is.EqualTo("ToggleBuilder"));
            Assert.That(BakeProgress.StepKey(BakeProgress.CollectInfo), Is.EqualTo("collect"));
            Assert.That(BakeProgress.StepKey(null), Is.EqualTo(""));
        }

        [Test]
        public void StepNamesReadAsWords() {
            Assert.That(BakeProgress.StepName("collect"), Is.EqualTo("Read components"));
            Assert.That(BakeProgress.StepName("ArmatureLinkService"), Is.EqualTo("Armature Link"));
            Assert.That(BakeProgress.StepName("UpgradeToVrcConstraintsService"), Is.EqualTo("Upgrade to VRC constraints"));
            Assert.That(BakeProgress.StepName("FixWriteDefaultsService"), Is.EqualTo("Fix write defaults"));
            Assert.That(BakeProgress.StepName("SpsSendersForAllService"), Is.EqualTo("SPS senders for all"));
            Assert.That(BakeProgress.StepName("MMDLayerFixBuilder"), Is.EqualTo("MMD layer fix"));
            Assert.That(BakeProgress.StepName("VRCFuryHapticTouchReceiverBuilder"), Is.EqualTo("Haptic touch receiver"));
        }

        [Test]
        public void ActionsMoveThroughPhasesByFeatureOrder() {
            var bake = new BakeProgress(Thresholds, phased: true);
            bake.Report(0, BakeProgress.CollectInfo, 0);
            Assert.That(bake.Current, Is.EqualTo(0));
            Assert.That(bake.Running.Name, Is.EqualTo("Read components"));

            bake.Report(0.1f, "CloneAllControllersService.Apply on Avatar (3)", 100);
            Assert.That(bake.EnterPhaseAt(2, 100), Is.False, "still Prepare");
            bake.Report(0.2f, "FullControllerBuilder.Apply on Outfit (41)", 300);
            Assert.That(bake.EnterPhaseAt(10, 300), Is.True, "FullController starts Build");

            Assert.That(bake.Current, Is.EqualTo(1));
            Assert.That(bake.StateOf(0), Is.EqualTo(BakeProgress.State.Done));
            Assert.That(bake.StateOf(1), Is.EqualTo(BakeProgress.State.Running));
            Assert.That(bake.StateOf(2), Is.EqualTo(BakeProgress.State.Pending));
            Assert.That(bake.Phases[0].Steps.Select(step => step.Key), Is.EqualTo(new[] { "collect", "CloneAllControllersService" }),
                "the step that opened Build moved out of Prepare");
            Assert.That(bake.Phases[1].Steps.Single().Key, Is.EqualTo("FullControllerBuilder"));
            Assert.That(bake.PhaseTicks(bake.Phases[0], 300), Is.EqualTo(300));
            Assert.That(bake.Phases[1].StartedAt, Is.EqualTo(0.2f), "the bar marks where Build began");
            Assert.That(bake.Phases[0].StartedAt, Is.Null);
            Assert.That(bake.Phases[2].StartedAt, Is.Null);
        }

        [Test]
        public void ARepeatedStepAccumulatesAndMovesToTheEnd() {
            var bake = new BakeProgress(Thresholds, phased: true);
            bake.Report(0, "ToggleBuilder.Apply on A (1)", 0);
            bake.Report(0, "FullControllerBuilder.Apply on B (2)", 10);
            bake.Report(0, "ToggleBuilder.Apply on C (3)", 30);
            var steps = bake.Phases[0].Steps;
            Assert.That(steps.Select(step => step.Key), Is.EqualTo(new[] { "FullControllerBuilder", "ToggleBuilder" }));
            Assert.That(bake.StepTicks(steps[1], 35), Is.EqualTo(15), "10 ticks before, 5 running now");
            Assert.That(bake.StepTicks(steps[0], 35), Is.EqualTo(20));
        }

        [Test]
        public void PhasesNeverGoBackAndMissingAnchorsHideTheirPhase() {
            var bake = new BakeProgress(new int?[] { null, 10, null, 30, 40 }, phased: true);
            Assert.That(bake.Phases[2].Available, Is.False);
            bake.Report(0, "A.Run on X (1)", 0);
            Assert.That(bake.EnterPhaseAt(35, 0), Is.True);
            Assert.That(bake.Current, Is.EqualTo(3), "skips the unanchored phase");
            bake.Report(0, "B.Run on X (2)", 1);
            Assert.That(bake.EnterPhaseAt(12, 1), Is.False, "an earlier FeatureOrder never moves back");
            Assert.That(bake.Current, Is.EqualTo(3));
        }

        [Test]
        public void WithoutPrioritiesPhasesAreGuessedFromServiceNames() {
            var bake = new BakeProgress(null, phased: false);
            bake.Report(0, BakeProgress.CollectInfo, 0);
            Assert.That(bake.Current, Is.EqualTo(0));
            bake.Report(0.1f, "ToggleBuilder.Apply on A (1)", 1);
            Assert.That(bake.Current, Is.EqualTo(1));
            bake.Report(0.9f, "SaveAssetsService.Run on Avatar (9)", 2);
            Assert.That(bake.Current, Is.EqualTo(4));
            bake.Report(1f, "ValidationService.Run on Avatar (10)", 3);
            Assert.That(bake.Current, Is.EqualTo(4), "never moves back");
        }

        [Test]
        public void TimesFormatInSecondsThenMinutes() {
            var frequency = System.Diagnostics.Stopwatch.Frequency;
            Assert.That(FuryProgressView.Format(frequency * 3 / 2), Is.EqualTo("1.5 s"));
            Assert.That(FuryProgressView.Format(frequency * 65), Is.EqualTo("1 m 05 s"));
        }
    }
}
