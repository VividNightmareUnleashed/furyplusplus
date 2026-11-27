using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.UIElements;
using C = FuryPlusPlus.FuryColors;

namespace FuryPlusPlus {
    /**
     * What a VRCFury bake has done so far: its major phases, each made of steps (one per VRCFury
     * service or feature builder), with times taken from stopwatch timestamps the caller passes in.
     * A phase is entered by the FeatureOrder of the action about to run; without that, by a guess
     * from the service name.
     */
    internal sealed class BakeProgress {
        internal enum State { Pending, Running, Done }

        /** Major phases and the VRCFury FeatureOrder member each one starts at. */
        internal static readonly (string Name, string StartsAt)[] PhaseDefinitions = {
            ("Prepare", null),
            ("Build", "FullController"),
            ("Optimize & fix", "UpgradeToVrcConstraints"),
            ("Menus", "MoveSpsMenus"),
            ("Save assets", "ResetAnimatorAfter"),
        };
        private const int BuildPhase = 1;
        private const int SavePhase = 4;

        internal const string CollectInfo = "Collecting VRCFury components";
        private const string CollectKey = "collect";

        internal sealed class Step {
            internal string Key;
            internal string Name;
            internal long Spent;
            internal long Started;
        }

        internal sealed class Phase {
            internal string Name;
            /** First FeatureOrder value of the phase; null when this VRCFury has no such member. */
            internal int? Threshold;
            /** Steps in the order they last started, so the running one is always last. */
            internal readonly List<Step> Steps = new List<Step>();
            /** VRCFury's progress fraction when the phase began; null until then, and for the first phase. */
            internal float? StartedAt;
            /** A phase with no FeatureOrder anchor never runs, so it is not shown. */
            internal bool Available => Threshold.HasValue;
        }

        internal readonly Phase[] Phases;
        internal int Current { get; private set; } = -1;
        internal Step Running { get; private set; }
        internal float Fraction { get; private set; }
        internal string Info { get; private set; } = "";

        private readonly bool phased;
        /** The running step was created by the latest report, not resumed. */
        private bool runningIsNew;

        /** `thresholds[i]`: FeatureOrder value where phase i starts. `phased`: action priorities are readable. */
        internal BakeProgress(IReadOnlyList<int?> thresholds, bool phased) {
            this.phased = phased;
            Phases = new Phase[PhaseDefinitions.Length];
            for (var i = 0; i < Phases.Length; i++) {
                Phases[i] = new Phase {
                    Name = PhaseDefinitions[i].Name,
                    Threshold = i == 0 ? int.MinValue : phased ? thresholds[i] : 0,
                };
            }
        }

        internal State StateOf(int phase) =>
            phase < Current ? State.Done : phase == Current ? State.Running : State.Pending;

        /** VRCFury reports progress just before each action runs. */
        internal void Report(float fraction, string info, long now) {
            Fraction = Mathf.Clamp01(fraction);
            Info = info ?? "";
            var key = StepKey(Info);
            var phase = Math.Max(Current, 0);
            if (!phased) phase = Math.Max(phase, GuessPhase(key));
            Enter(phase, key, now);
        }

        /** The action about to run has FeatureOrder `ordinal`. True when that moved the bake into a later phase. */
        internal bool EnterPhaseAt(int ordinal, long now) {
            if (!phased || Running == null) return false;
            var target = Current;
            for (var i = Current + 1; i < Phases.Length; i++) {
                if (Phases[i].Threshold.HasValue && ordinal >= Phases[i].Threshold.Value) target = i;
            }
            if (target == Current) return false;
            var key = Running.Key;
            // The report filed this step under the old phase a moment ago; move it.
            if (runningIsNew) {
                Phases[Current].Steps.Remove(Running);
                Running = null;
            }
            Enter(target, key, now);
            return true;
        }

        internal long StepTicks(Step step, long now) =>
            step.Spent + (step == Running ? now - step.Started : 0);

        internal long PhaseTicks(Phase phase, long now) {
            long total = 0;
            foreach (var step in phase.Steps) total += StepTicks(step, now);
            return total;
        }

        private void Enter(int phase, string key, long now) {
            if (Running != null) Running.Spent += now - Running.Started;
            if (phase > Current && phase > 0) Phases[phase].StartedAt = Fraction;
            Current = Math.Max(Current, phase);
            var steps = Phases[Current].Steps;
            var step = steps.Find(candidate => candidate.Key == key);
            runningIsNew = step == null;
            if (step == null) step = new Step { Key = key, Name = StepName(key) };
            else steps.Remove(step);
            steps.Add(step);
            step.Started = now;
            Running = step;
        }

        private static int GuessPhase(string key) {
            if (key == CollectKey) return 0;
            return key == "SaveAssetsService" ? SavePhase : BuildPhase;
        }

        /**
         * The service or builder type in a VRCFury progress message:
         * "ArmatureLinkService.Apply on Body (12)" and "ArmatureLinkService (12) Skipped (...)"
         * both give "ArmatureLinkService".
         */
        internal static string StepKey(string info) {
            if (string.IsNullOrEmpty(info)) return "";
            if (info.StartsWith(CollectInfo, StringComparison.Ordinal)) return CollectKey;
            var head = info;
            var on = head.IndexOf(" on ", StringComparison.Ordinal);
            if (on >= 0) head = head.Substring(0, on);
            var paren = head.IndexOf(" (", StringComparison.Ordinal);
            if (paren >= 0) head = head.Substring(0, paren);
            var dot = head.IndexOf('.');
            return (dot > 0 ? head.Substring(0, dot) : head).Trim();
        }

        private static readonly Dictionary<string, string> KnownSteps = new Dictionary<string, string>(StringComparer.Ordinal) {
            { CollectKey, "Read components" },
            { "ArmatureLinkService", "Armature Link" },
            { "ToggleBuilder", "Toggles" },
            { "FullControllerBuilder", "Full Controller" },
            { "LayerToTreeService", "Blendtree conversion" },
            { "TreeFlatteningService", "Blendtree flattening" },
            { "BlendshapeOptimizerBuilder", "Blendshape Optimizer" },
            { "SaveAssetsService", "Save assets" },
        };

        private static readonly Dictionary<string, string> Acronyms = new Dictionary<string, string>(StringComparer.Ordinal) {
            { "Vrc", "VRC" }, { "Vrcf", "VRCF" }, { "Vrcfury", "VRCFury" }, { "Sps", "SPS" }, { "Fx", "FX" },
            { "Mmd", "MMD" }, { "Dbt", "DBT" }, { "Tps", "TPS" }, { "Dps", "DPS" }, { "Osc", "OSC" },
            { "Aap", "AAP" }, { "Aaps", "AAPs" }, { "Ndmf", "NDMF" },
        };

        /** "UpgradeToVrcConstraintsService" reads "Upgrade to VRC constraints". */
        internal static string StepName(string key) {
            if (string.IsNullOrEmpty(key)) return "";
            if (KnownSteps.TryGetValue(key, out var known)) return known;
            var stem = key;
            // VRCFury's own feature types ("VRCFuryHapticTouchReceiver") need no brand prefix here.
            if (stem.Length > 7 && stem.StartsWith("VRCFury", StringComparison.Ordinal)) stem = stem.Substring(7);
            foreach (var suffix in new[] { "Service", "Builder" }) {
                if (stem.Length > suffix.Length && stem.EndsWith(suffix, StringComparison.Ordinal)) {
                    stem = stem.Substring(0, stem.Length - suffix.Length);
                    break;
                }
            }
            var words = new List<string>();
            var word = new StringBuilder();
            for (var i = 0; i < stem.Length; i++) {
                var c = stem[i];
                var boundary = word.Length > 0 && char.IsUpper(c)
                               && (char.IsLower(stem[i - 1]) || (i + 1 < stem.Length && char.IsLower(stem[i + 1])));
                if (boundary) {
                    words.Add(word.ToString());
                    word.Clear();
                }
                word.Append(c);
            }
            if (word.Length > 0) words.Add(word.ToString());
            for (var i = 0; i < words.Count; i++) {
                if (Acronyms.TryGetValue(words[i], out var acronym)) words[i] = acronym;
                else if (i > 0 && words[i].Length > 1 && !IsAllUpper(words[i])) words[i] = words[i].ToLowerInvariant();
            }
            return string.Join(" ", words);
        }

        private static bool IsAllUpper(string text) {
            foreach (var c in text) {
                if (char.IsLetter(c) && !char.IsUpper(c)) return false;
            }
            return true;
        }
    }

    /**
     * Fury++'s content for VRCFury's build progress window. VRCFury bakes on the main thread, which
     * blocks the editor loop and its scheduler, so nothing here is timed by it: Sync() runs when the
     * bake moves on and Tick() before every repaint, and both read the stopwatch at that moment.
     */
    internal sealed class FuryProgressView {
        internal const float Width = 500;
        private const int MaxStepRows = 4;
        private const float PhaseHeight = 30;
        private const float PhaseGap = 1;
        private const float StepHeight = 25;
        private const float StepPadTop = 1;
        private const float StepPadBottom = 3;
        /** How long a phase's steps take to unfold or fold up, and to fade in or out. */
        private const double FoldSeconds = 0.35;
        private const double FadeSeconds = 0.25;

        private static readonly Color RunningGround = new Color(0.263f, 0.239f, 0.306f);
        private static readonly Color LiquidTrack = new Color(0.122f, 0.031f, 0.212f);
        private static readonly Color StockTrack = new Color(0.165f, 0.114f, 0.051f);
        private static readonly Color TickInk = new Color(0.051f, 0.051f, 0.051f, 0.55f);

        private sealed class PhaseRow {
            internal VisualElement Container;
            internal VisualElement Header;
            internal StatusIcon Icon;
            internal Label Name;
            internal Label Time;
            internal Chevron Chevron;
        }

        private sealed class StepRow {
            internal VisualElement Root;
            internal StatusIcon Icon;
            internal Label Name;
            internal Label Time;
        }

        /**
         * The step rows under one phase. Two take turns, so the phase that just finished folds up
         * while the next one unfolds.
         */
        private sealed class StepList {
            internal readonly VisualElement Box = Ui.Column();
            internal readonly VisualElement Inner = Ui.Column();
            internal readonly StepRow[] Rows = new StepRow[MaxStepRows];
            internal int Phase = -1;
            private bool open;
            private bool pending;
            private float heightFrom, heightTo, fadeFrom, fadeTo;
            private long heightChanged, fadeChanged;

            internal StepList() {
                Box.style.flexShrink = 0;
                Box.style.overflow = Overflow.Hidden;
                Box.style.height = 0;
                Box.style.display = DisplayStyle.None;
                Inner.style.flexShrink = 0;
                Inner.style.paddingTop = StepPadTop;
                Inner.style.paddingBottom = StepPadBottom;
                Box.Add(Inner);
            }

            /** Starts closed and empty, for a phase it was not showing. */
            internal void Reset(int phase) {
                Phase = phase;
                open = false;
                heightFrom = heightTo = fadeFrom = fadeTo = 0;
                heightChanged = fadeChanged = 0;
                pending = true;
            }

            /** Unfolds to `rows` step rows, or folds up. */
            internal void Aim(bool open, int rows, long now) {
                if (open != this.open) {
                    fadeFrom = Opacity(now);
                    fadeTo = open ? 1 : 0;
                    fadeChanged = now;
                    this.open = open;
                }
                var target = open ? StepPadTop + StepPadBottom + rows * StepHeight : 0;
                if (!Mathf.Approximately(target, heightTo)) {
                    heightFrom = Height(now);
                    heightTo = target;
                    heightChanged = now;
                }
                pending = true;
            }

            internal void Apply(long now) {
                var moving = Seconds(now - heightChanged) < FoldSeconds || Seconds(now - fadeChanged) < FadeSeconds;
                if (!moving && !pending) return;
                pending = moving;
                var height = Height(now);
                Box.style.height = height;
                Box.style.opacity = Opacity(now);
                Box.style.display = open || height > 0.5f ? DisplayStyle.Flex : DisplayStyle.None;
            }

            private float Height(long now) => Mathf.Lerp(heightFrom, heightTo, Ease(Seconds(now - heightChanged) / FoldSeconds));

            private float Opacity(long now) => Mathf.Lerp(fadeFrom, fadeTo, Ease(Seconds(now - fadeChanged) / FadeSeconds));
        }

        private readonly BakeProgress model;
        private readonly Color accent;
        private readonly VisualElement view;
        private readonly PhaseRow[] phaseRows;
        private readonly StepList[] stepLists = { new StepList(), new StepList() };
        private int activeList;
        private readonly VisualElement[] tickMarks;
        private readonly Label subtitle;
        private readonly Label currentName;
        private readonly Label currentTime;
        private readonly Label percent;
        private readonly Label infoLabel;
        private readonly VisualElement fill;
        private readonly LiquidFillElement liquid;
        private readonly long opened = Stopwatch.GetTimestamp();
        private readonly List<VisualElement> hiddenStock = new List<VisualElement>();
        private VisualElement host;
        private Label runningTime;

        internal float Height { get; }

        internal FuryProgressView(BakeProgress model, string title, string subtitleText, string warning, bool liquidFill) {
            this.model = model;
            var warn = warning != null;
            accent = warn ? C.Yellow : C.PurpleInk;

            view = Ui.Column();
            view.style.position = Position.Absolute;
            view.style.left = view.style.top = view.style.right = view.style.bottom = 0;
            view.style.backgroundColor = C.Window;
            view.style.borderTopWidth = view.style.borderBottomWidth = view.style.borderLeftWidth = view.style.borderRightWidth = 2;
            view.style.borderTopColor = view.style.borderBottomColor = view.style.borderLeftColor = view.style.borderRightColor =
                warn ? C.Yellow : C.Purple;

            // Header: the brand tag, what is being built, and a gently pulsing status line.
            var header = Ui.Row();
            header.style.flexShrink = 0;
            header.style.backgroundColor = C.Raised;
            Ui.Pad(header, 12, 16);
            Ui.Border(header, C.Line, top: false, sides: false);
            var tag = new SlantPlate(C.Tag, 9) { style = { height = 28, flexShrink = 0 } };
            tag.Add(Ui.Text("FURY", 21, C.Orange, FontStyle.BoldAndItalic));
            tag.Add(Ui.Text("++", 21, C.PurpleInk, FontStyle.BoldAndItalic));
            var titles = Ui.Column();
            titles.style.flexShrink = 1;
            titles.Add(Ui.Text(title, 13, C.Bright, FontStyle.Bold));
            subtitle = Ui.Mono(Ui.Text(subtitleText, 11, C.Dim));
            subtitle.style.marginTop = 1;
            subtitle.style.alignSelf = Align.FlexStart;
            subtitle.style.transformOrigin = new TransformOrigin(Length.Percent(0), Length.Percent(50), 0);
            titles.Add(subtitle);
            header.With(12, tag, titles);
            view.Add(header);
            var height = 12 + 28 + 12 + 1f;

            if (warn) {
                var strip = Ui.Row();
                strip.style.flexShrink = 0;
                strip.style.alignItems = Align.FlexStart;
                strip.style.backgroundColor = C.WarnGround;
                Ui.Pad(strip, 8, 16);
                Ui.Border(strip, C.Line, top: false, sides: false);
                var mark = new VisualElement { style = { width = 8, height = 8, marginTop = 4, flexShrink = 0, backgroundColor = C.Yellow } };
                var text = Ui.Text(warning, 12, C.WarnInk);
                text.style.flexShrink = 1;
                strip.With(8, mark, text);
                view.Add(strip);
                height += 52;
            }

            // Overall progress: the running step, VRCFury's own percentage, its bar and status line.
            var progress = Ui.Column();
            progress.style.flexShrink = 0;
            Ui.Pad(progress, 12, 16);
            var line = Ui.Row();
            line.style.alignItems = Align.FlexEnd;
            currentName = NoWrap(Ui.Text("", 12, accent, FontStyle.Bold));
            currentName.style.flexShrink = 1;
            currentTime = Ui.Mono(Ui.Text("", 11, C.Dim));
            percent = Ui.Mono(Ui.Text("0%", 12, C.Bright, FontStyle.Bold));
            line.With(8, currentName, currentTime, Ui.Spacer(), percent);
            progress.Add(line);

            var track = new VisualElement {
                style = { height = 14, marginTop = 7, overflow = Overflow.Hidden, backgroundColor = warn ? StockTrack : LiquidTrack },
            };
            Ui.Border(track, C.Tag);
            fill = new VisualElement {
                style = {
                    position = Position.Absolute, left = 0, top = 0, bottom = 0, width = Length.Percent(0),
                    overflow = Overflow.Hidden,
                    backgroundColor = warn ? C.Orange : liquidFill ? LiquidFillElement.BaseColor : C.Purple,
                },
            };
            if (liquidFill && !warn) {
                liquid = new LiquidFillElement();
                fill.Add(liquid);
            }
            track.Add(fill);
            // A mark where each phase began, drawn over the fill.
            tickMarks = new VisualElement[model.Phases.Length];
            for (var i = 1; i < tickMarks.Length; i++) {
                tickMarks[i] = new VisualElement {
                    pickingMode = PickingMode.Ignore,
                    style = {
                        position = Position.Absolute, top = 0, bottom = 0, width = 1,
                        backgroundColor = TickInk, display = DisplayStyle.None,
                    },
                };
                track.Add(tickMarks[i]);
            }
            progress.Add(track);
            infoLabel = NoWrap(Ui.Mono(Ui.Text("", 11, C.Dim)));
            infoLabel.style.marginTop = 7;
            progress.Add(infoLabel);
            view.Add(progress);
            height += 84;

            // Phases; the running one unfolds into its steps.
            var list = Ui.Column();
            list.style.flexGrow = 1;
            list.style.overflow = Overflow.Hidden;
            list.style.paddingTop = 4;
            list.style.paddingBottom = 8;
            list.style.paddingLeft = list.style.paddingRight = 8;
            Ui.Border(list, C.Raised, bottom: false, sides: false);
            phaseRows = new PhaseRow[model.Phases.Length];
            var shownPhases = 0;
            for (var i = 0; i < model.Phases.Length; i++) {
                var row = new PhaseRow { Container = Ui.Column(), Header = Ui.Row() };
                row.Container.style.flexShrink = 0;
                if (i > 0) row.Container.style.marginTop = PhaseGap;
                row.Header.style.height = PhaseHeight;
                row.Header.style.flexShrink = 0;
                row.Header.style.paddingLeft = row.Header.style.paddingRight = 10;
                row.Header.style.borderTopLeftRadius = row.Header.style.borderTopRightRadius =
                    row.Header.style.borderBottomLeftRadius = row.Header.style.borderBottomRightRadius = 3;
                row.Icon = new StatusIcon(major: true) { Accent = accent };
                row.Name = NoWrap(Ui.Text(model.Phases[i].Name, 13, C.Dim, FontStyle.Bold));
                row.Name.style.flexGrow = 1;
                row.Name.style.flexShrink = 1;
                row.Time = TimeLabel(11);
                row.Chevron = new Chevron();
                row.Header.With(10, row.Icon, row.Name, row.Time, row.Chevron);
                row.Container.Add(row.Header);
                if (!model.Phases[i].Available) row.Container.style.display = DisplayStyle.None;
                else shownPhases++;
                list.Add(row.Container);
                phaseRows[i] = row;
            }

            foreach (var steps in stepLists) {
                for (var i = 0; i < MaxStepRows; i++) {
                    var row = new StepRow { Root = Ui.Row() };
                    row.Root.style.height = StepHeight;
                    row.Root.style.flexShrink = 0;
                    row.Root.style.paddingLeft = 34;
                    row.Root.style.paddingRight = 30;
                    row.Icon = new StatusIcon(major: false) { Accent = accent };
                    row.Name = NoWrap(Ui.Text("", 12));
                    row.Name.style.flexGrow = 1;
                    row.Name.style.flexShrink = 1;
                    row.Time = TimeLabel(11);
                    row.Root.With(10, row.Icon, row.Name, row.Time);
                    row.Root.style.display = DisplayStyle.None;
                    steps.Inner.Add(row.Root);
                    steps.Rows[i] = row;
                }
            }
            view.Add(list);
            height += 1 + 4 + 8 + shownPhases * PhaseHeight + (shownPhases - 1) * PhaseGap
                      + StepPadTop + StepPadBottom + MaxStepRows * StepHeight;

            Height = height + 4;
        }

        /** Hides VRCFury's own content (kept, so Detach can bring it back) and shows this view instead. */
        internal void Attach(VisualElement root) {
            host = root;
            foreach (var child in root.Children()) hiddenStock.Add(child);
            foreach (var child in hiddenStock) child.style.display = DisplayStyle.None;
            // VRCFury's stylesheet pins the root at the stock window's 250 px.
            root.style.height = Length.Percent(100);
            root.Add(view);
            // Animates while the Editor has frames to spare; during the bake, Tick() is called directly.
            view.schedule.Execute(Tick).Every(33);
            Sync();
            Tick();
        }

        internal void Detach() {
            view.RemoveFromHierarchy();
            foreach (var child in hiddenStock) child.style.display = StyleKeyword.Null;
            hiddenStock.Clear();
            if (host != null) host.style.height = StyleKeyword.Null;
            host = null;
        }

        /** Rebuilds the phase and step rows from the model; call after the bake moved on. */
        internal void Sync() {
            var now = Stopwatch.GetTimestamp();
            for (var i = 0; i < phaseRows.Length; i++) {
                var row = phaseRows[i];
                var state = model.StateOf(i);
                var running = state == BakeProgress.State.Running;
                row.Icon.Kind = state == BakeProgress.State.Done ? StatusIcon.Shape.Check
                    : running ? StatusIcon.Shape.Pulse : StatusIcon.Shape.Ring;
                row.Name.style.color = state == BakeProgress.State.Pending ? C.Dim : C.Bright;
                row.Header.style.backgroundColor = running ? RunningGround : Color.clear;
                StyleTime(row.Time, running);
                // A phase VRCFury had no actions for shows its check and no time.
                var ran = state != BakeProgress.State.Pending && model.Phases[i].Steps.Count > 0;
                SetText(row.Time, ran ? Format(model.PhaseTicks(model.Phases[i], now)) : "");
                row.Chevron.Expanded = running;
            }
            for (var i = 1; i < tickMarks.Length; i++) {
                var at = model.Phases[i].StartedAt;
                var shown = at.HasValue && at.Value > 0 && at.Value < 1;
                tickMarks[i].style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
                if (shown) tickMarks[i].style.left = Length.Percent(at.Value * 100);
            }

            runningTime = null;
            if (model.Current < 0) return;
            var steps = stepLists[activeList];
            if (steps.Phase != model.Current) {
                if (steps.Phase >= 0) steps.Aim(false, 0, now);
                activeList = 1 - activeList;
                steps = stepLists[activeList];
                steps.Reset(model.Current);
                phaseRows[model.Current].Container.Add(steps.Box);
            }

            var done = model.Phases[model.Current].Steps;
            var overflow = done.Count > MaxStepRows;
            var shownSteps = overflow ? MaxStepRows - 1 : done.Count;
            var first = done.Count - shownSteps;
            var r = 0;
            if (overflow) {
                long earlier = 0;
                for (var k = 0; k < first; k++) earlier += model.StepTicks(done[k], now);
                ShowStep(steps.Rows[r++], StatusIcon.Shape.Check, first == 1 ? "1 earlier step" : first + " earlier steps",
                    Format(earlier), false);
            }
            for (var k = first; k < done.Count; k++) {
                var step = done[k];
                var running = step == model.Running;
                var row = steps.Rows[r++];
                ShowStep(row, running ? StatusIcon.Shape.Spinner : StatusIcon.Shape.Check, step.Name,
                    Format(model.StepTicks(step, now)), running);
                if (running) runningTime = row.Time;
            }
            var used = r;
            for (; r < MaxStepRows; r++) steps.Rows[r].Root.style.display = DisplayStyle.None;
            steps.Aim(true, used, now);

            SetText(currentName, model.Running?.Name ?? "");
            SetText(percent, Mathf.RoundToInt(model.Fraction * 100) + "%");
            fill.style.width = Length.Percent(model.Fraction * 100);
            SetText(infoLabel, model.Info);
        }

        /** Advances live times and animations to now; call before every repaint. */
        internal void Tick() {
            var now = Stopwatch.GetTimestamp();
            if (model.Running != null && model.Current >= 0) {
                var stepText = Format(model.StepTicks(model.Running, now));
                SetText(currentTime, stepText);
                if (runningTime != null) SetText(runningTime, stepText);
                SetText(phaseRows[model.Current].Time, Format(model.PhaseTicks(model.Phases[model.Current], now)));
            }
            foreach (var row in phaseRows) {
                if (row.Icon.Animating) row.Icon.MarkDirtyRepaint();
                if (row.Chevron.Animating) row.Chevron.MarkDirtyRepaint();
            }
            foreach (var steps in stepLists) {
                steps.Apply(now);
                foreach (var row in steps.Rows) {
                    if (row.Icon.Animating) row.Icon.MarkDirtyRepaint();
                }
            }
            liquid?.MarkDirtyRepaint();

            var seconds = Seconds(now - opened);
            var pulse = 1f + 0.02f * (1f - Mathf.Cos((float)(seconds * 2 * Math.PI / 0.9)));
            subtitle.style.scale = new Scale(new Vector3(pulse, pulse, 1));
        }

        private void ShowStep(StepRow row, StatusIcon.Shape shape, string name, string time, bool running) {
            row.Root.style.display = DisplayStyle.Flex;
            row.Icon.Kind = shape;
            SetText(row.Name, name);
            row.Name.style.color = running ? C.Bright : C.Ink;
            row.Name.style.unityFontStyleAndWeight = running ? FontStyle.Bold : FontStyle.Normal;
            SetText(row.Time, time);
            StyleTime(row.Time, running);
        }

        /** The running phase's and step's times stand out in the accent color. */
        private void StyleTime(Label time, bool running) {
            time.style.color = running ? accent : C.Ink;
            time.style.unityFontStyleAndWeight = running ? FontStyle.Bold : FontStyle.Normal;
        }

        private static Label TimeLabel(float size) {
            // Wide enough for "1 m 05 s".
            var label = Ui.Mono(Ui.Text("", size, C.Ink));
            label.style.width = 52;
            label.style.flexShrink = 0;
            label.style.unityTextAlign = TextAnchor.MiddleRight;
            return NoWrap(label);
        }

        private static Label NoWrap(Label label) {
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.style.overflow = Overflow.Hidden;
            label.style.textOverflow = TextOverflow.Ellipsis;
            return label;
        }

        private static void SetText(Label label, string text) {
            if (label.text != text) label.text = text;
        }

        private static double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;

        /** Slow in, slow out, for t from 0 to 1 (clamped). */
        private static float Ease(double t) {
            var x = Mathf.Clamp01((float)t);
            return x * x * (3 - 2 * x);
        }

        internal static string Format(long ticks) {
            var seconds = Seconds(ticks);
            if (seconds < 60) return seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
            var minutes = (int)(seconds / 60);
            return minutes + " m " + (seconds - minutes * 60).ToString("00", CultureInfo.InvariantCulture) + " s";
        }

        /**
         * Phase and step status in a 16 px box: a hollow ring (waiting), a ring with a pulsing dot
         * (running phase), a spinning arc (running step) and a check that pops in (done).
         */
        internal sealed class StatusIcon : VisualElement {
            internal enum Shape { Ring, Pulse, Spinner, Check }

            private const float Size = 16;
            private const double PopSeconds = 0.35;
            private static readonly Color SpinnerTrack = new Color(0.306f, 0.271f, 0.345f);
            private static readonly Color RingMajor = new Color(0.48f, 0.48f, 0.48f);
            private static readonly Color RingMinor = new Color(0.43f, 0.43f, 0.43f);
            /** The check's stroke, relative to the box center. */
            private static readonly Vector2[] CheckPoints = { new Vector2(-4.5f, 0.4f), new Vector2(-1.5f, 3.4f), new Vector2(4.5f, -3.2f) };

            private readonly bool major;
            private Shape shape = Shape.Ring;
            private long changed = Stopwatch.GetTimestamp();

            internal Color Accent;

            internal StatusIcon(bool major) {
                this.major = major;
                style.width = style.height = Size;
                style.flexShrink = 0;
                generateVisualContent += Draw;
            }

            internal Shape Kind {
                set {
                    if (shape == value) return;
                    shape = value;
                    changed = Stopwatch.GetTimestamp();
                    MarkDirtyRepaint();
                }
            }

            internal bool Animating =>
                shape == Shape.Pulse || shape == Shape.Spinner || (shape == Shape.Check && Age() < PopSeconds);

            private double Age() => Seconds(Stopwatch.GetTimestamp() - changed);

            private static double Clock() => Seconds(Stopwatch.GetTimestamp());

            private void Draw(MeshGenerationContext context) {
                if (layout.width <= 0 || layout.height <= 0) return;
                var center = new Vector2(layout.width / 2, layout.height / 2);
                var painter = context.painter2D;
                painter.lineCap = LineCap.Round;
                painter.lineJoin = LineJoin.Round;
                switch (shape) {
                    case Shape.Ring:
                        if (major) Circle(painter, center, 5f, 1.4f, RingMajor);
                        else Circle(painter, center, 4.2f, 1.3f, RingMinor);
                        break;
                    case Shape.Pulse: {
                        Circle(painter, center, 6.2f, 1.6f, Accent);
                        var phase = (float)(Clock() * 2 * Math.PI / 0.8);
                        var dot = Accent;
                        dot.a = 0.55f + 0.45f * (0.5f + 0.5f * Mathf.Sin(phase));
                        painter.fillColor = dot;
                        painter.BeginPath();
                        painter.Arc(center, 3f, Angle.Degrees(0), Angle.Degrees(360));
                        painter.Fill();
                        break;
                    }
                    case Shape.Spinner: {
                        Circle(painter, center, 5.2f, 1.8f, SpinnerTrack);
                        // A quarter arc from 12 o'clock, once around every 0.9 s.
                        var start = (float)(Clock() * 400 % 360) - 90;
                        painter.strokeColor = Accent;
                        painter.lineWidth = 1.8f;
                        painter.BeginPath();
                        painter.Arc(center, 5.2f, Angle.Degrees(start), Angle.Degrees(start + 90));
                        painter.Stroke();
                        break;
                    }
                    case Shape.Check: {
                        var age = Age();
                        var scale = 1f;
                        var alpha = 1f;
                        if (age < PopSeconds) {
                            var t = (float)(age / PopSeconds);
                            scale = t < 0.7f ? Mathf.Lerp(0.4f, 1.15f, t / 0.7f) : Mathf.Lerp(1.15f, 1f, (t - 0.7f) / 0.3f);
                            alpha = Mathf.Clamp01(t / 0.7f);
                        }
                        var color = C.Green;
                        color.a = alpha;
                        painter.strokeColor = color;
                        painter.lineWidth = 1.9f * scale;
                        painter.BeginPath();
                        painter.MoveTo(center + CheckPoints[0] * scale);
                        painter.LineTo(center + CheckPoints[1] * scale);
                        painter.LineTo(center + CheckPoints[2] * scale);
                        painter.Stroke();
                        break;
                    }
                }
            }

            private static void Circle(Painter2D painter, Vector2 center, float radius, float width, Color color) {
                painter.strokeColor = color;
                painter.lineWidth = width;
                painter.BeginPath();
                painter.Arc(center, radius, Angle.Degrees(0), Angle.Degrees(360));
                painter.Stroke();
            }
        }

        /** Points right when collapsed and turns to point down when expanded. */
        internal sealed class Chevron : VisualElement {
            private static readonly Color Ink = new Color(0.55f, 0.55f, 0.55f);
            /** The collapsed stroke in its 10 px box. */
            private static readonly Vector2[] Points = { new Vector2(3, 2), new Vector2(6.5f, 5), new Vector2(3, 8) };
            private static readonly Vector2 Pivot = new Vector2(5, 5);

            private bool expanded;
            private float angleFrom;
            private long changed;

            internal Chevron() {
                style.width = style.height = 10;
                style.flexShrink = 0;
                generateVisualContent += Draw;
            }

            internal bool Expanded {
                set {
                    if (expanded == value) return;
                    angleFrom = CurrentAngle();
                    expanded = value;
                    changed = Stopwatch.GetTimestamp();
                    MarkDirtyRepaint();
                }
            }

            internal bool Animating => Seconds(Stopwatch.GetTimestamp() - changed) < FadeSeconds;

            private float CurrentAngle() {
                var to = expanded ? 90f : 0f;
                return Mathf.Lerp(angleFrom, to, Ease(Seconds(Stopwatch.GetTimestamp() - changed) / FadeSeconds));
            }

            private void Draw(MeshGenerationContext context) {
                var radians = CurrentAngle() * Mathf.Deg2Rad;
                var cos = Mathf.Cos(radians);
                var sin = Mathf.Sin(radians);
                Vector2 Turn(Vector2 point) {
                    var d = point - Pivot;
                    return Pivot + new Vector2(d.x * cos - d.y * sin, d.x * sin + d.y * cos);
                }
                var painter = context.painter2D;
                painter.strokeColor = Ink;
                painter.lineWidth = 1.5f;
                painter.lineCap = LineCap.Round;
                painter.lineJoin = LineJoin.Round;
                painter.BeginPath();
                painter.MoveTo(Turn(Points[0]));
                painter.LineTo(Turn(Points[1]));
                painter.LineTo(Turn(Points[2]));
                painter.Stroke();
            }
        }
    }
}
