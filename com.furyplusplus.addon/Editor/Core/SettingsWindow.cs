using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using AvatarDescriptor = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor;
using C = FuryPlusPlus.FuryColors;

namespace FuryPlusPlus {
    /**
     * Tools > FuryPlusPlus > Settings, in UI Toolkit. It can open before Bootstrap ran or without
     * VRCFury, so it renders from ModuleRegistry.GetStatus. Every number shown is measured during a
     * bake or projected from the picked avatar by Estimators; an empty spot means "no data yet".
     * The tree is rebuilt whenever the state it shows changes (polled twice a second).
     */
    internal class SettingsWindow : EditorWindow {
        private const string TabKey = "FuryPlusPlus.SettingsTab";
        private const string BreakdownKey = "FuryPlusPlus.BakeBreakdown";
        private const string TargetKey = "FuryPlusPlus.AnalyzeTarget";

        private sealed class Tab {
            internal ModuleKind Kind;
            internal string Title;
            internal string Note;
            /** Display order of group titles; unknown groups follow, "Other" comes last. */
            internal string[] GroupOrder;
        }

        private static readonly Tab[] Tabs = {
            new Tab {
                Kind = ModuleKind.Speed, Title = "Speed",
                Note = "Faster bakes. Output stays the same unless an option says otherwise.",
                GroupOrder = new[] { "Armature & links", "Controllers & animation", "SPS", "Play-mode iteration" },
            },
            new Tab {
                Kind = ModuleKind.Quality, Title = "Quality",
                Note = "Changes the bake output on purpose: fewer layers, clips and sync bits.",
                GroupOrder = new[] { "Animator layers", "Animation clips", "Parameter compressor (sync bits)" },
            },
            new Tab {
                Kind = ModuleKind.Pass, Title = "Parameters",
                Note = "Runs on the finished avatar, after VRCFury.",
                GroupOrder = new[] { "Synced parameters" },
            },
            new Tab {
                Kind = ModuleKind.Cosmetic, Title = "Extras",
                Note = "Editor visuals and diagnostics. Never changes the bake output.",
                GroupOrder = new[] { "Editor visuals" },
            },
        };

        /** Profiler phase names (VRCFury "Service.Method" keys) mapped onto readable areas. */
        private static readonly (string Match, string Category)[] CategoryMap = {
            ("ArmatureLink", "Armature & links"), ("ObjectMove", "Armature & links"),
            ("FindAnimatedTransforms", "Armature & links"), ("Physbone", "Armature & links"),
            ("SaveAssets", "Asset saving"), ("AssetDatabase", "Asset saving"),
            ("Haptic", "SPS & haptics"), ("Sps", "SPS & haptics"), ("Plug", "SPS & haptics"),
            ("Socket", "SPS & haptics"),
            ("Toggle", "Controllers & animation"), ("LayerToTree", "Controllers & animation"),
            ("Controller", "Controllers & animation"), ("Animator", "Controllers & animation"),
            ("AvatarBindingState", "Controllers & animation"), ("FixMasks", "Controllers & animation"),
            ("AllClips", "Controllers & animation"), ("Param", "Controllers & animation"),
            ("Menu", "Controllers & animation"),
        };

        // Serialized to survive script reloads; SessionState re-resolves it after play mode.
        [SerializeField] private AvatarDescriptor estimateTarget;
        private bool autoPickedTarget;
        private Estimators.Result? analysis;
        private ScrollView scroll;
        private string shownState;

        internal static void Open() {
            var window = GetWindow<SettingsWindow>(utility: false, title: "FuryPlusPlus", focus: true);
            window.minSize = new Vector2(480, 520);
            window.Show();
        }

        private void CreateGUI() {
            titleContent = new GUIContent("FuryPlusPlus", TabIcon());
            if (estimateTarget == null && !autoPickedTarget) {
                autoPickedTarget = true;
                estimateTarget = RestoreTarget() ?? FindObjectOfType<AvatarDescriptor>();
            }
            Rebuild();
            rootVisualElement.schedule.Execute(() => {
                if (State() != shownState) Rebuild();
            }).Every(500);
        }

        /** Everything the window shows, so it can rebuild only when something changed. */
        private string State() {
            var state = new StringBuilder();
            var compat = Bootstrap.Compat;
            state.Append(compat?.PackageVersion).Append(compat?.BlockReason).Append(Bootstrap.DisabledReason)
                .Append(Settings.MasterEnabled).Append(Settings.OnlineChecks).Append(Settings.DetailedProfiling)
                .Append(OnlineChecks.Status).Append(OnlineChecks.PendingChange).Append(OnlineChecks.NewerRelease)
                .Append(OnlineChecks.IsChecking).Append(BakeHistory.Version).Append(BakeHistory.BenchmarkPending)
                .Append(DbtConsolidationPass.LastMergedLayers).Append(SessionState.GetInt(TabKey, 0))
                .Append(SessionState.GetBool(BreakdownKey, true));
            foreach (var module in ModuleRegistry.All) {
                state.Append(ModuleRegistry.GetStatus(module).State).Append(Settings.GetModulePref(module))
                    .Append(GainChip(module)?.Text);
                foreach (var option in module.Options) state.Append(module.IsOn(option));
                foreach (var option in module.ListOptions) state.Append(Settings.GetListOption(module, option));
            }
            return state.ToString();
        }

        private void Rebuild() {
            var offset = scroll?.scrollOffset ?? Vector2.zero;
            var root = rootVisualElement;
            root.Clear();
            root.style.backgroundColor = C.Window;

            root.Add(BrandHeader());
            root.Add(StatusLine());
            if (OnlineChecks.PendingChange != null) root.Add(PendingChangeLine());

            scroll = new ScrollView(ScrollViewMode.Vertical) {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                style = { flexGrow = 1 },
            };
            var body = Ui.Column();
            body.style.opacity = Settings.MasterEnabled ? 1f : 0.4f;
            body.SetEnabled(Settings.MasterEnabled);
            body.Add(LastBakeSection());
            body.Add(ProjectionCards());
            var breakdown = BreakdownSection();
            if (breakdown != null) body.Add(breakdown);
            body.Add(TabStrip(out var tab));
            body.Add(ModuleList(tab));
            scroll.Add(body);
            root.Add(scroll);
            root.Add(Footer());

            shownState = State();
            scroll.schedule.Execute(() => scroll.scrollOffset = offset);
        }

        // ---- Header and status -------------------------------------------------------------

        private VisualElement BrandHeader() {
            var header = Ui.Row();
            header.style.backgroundColor = C.Raised;
            header.style.flexShrink = 0;
            Ui.Pad(header, 16, 16);
            Ui.Border(header, C.Line, top: false, sides: false);

            var brand = new SlantPlate(C.Tag, 11) { style = { height = 34, flexShrink = 0 } };
            brand.Add(Ui.Text("FURY", 26, C.Orange, FontStyle.BoldAndItalic));
            brand.Add(Ui.Text("++", 26, C.PurpleInk, FontStyle.BoldAndItalic));

            var compat = Bootstrap.Compat;
            var identity = Mono(Ui.Text($"{Versions.FuryPlusPlus} · VRCFury {compat?.PackageVersion ?? "not loaded"}", 11, C.Dim));
            identity.style.flexShrink = 1;

            header.With(14, brand, identity, Ui.Spacer());
            header.Add(Ui.Text("Optimizations", 12, C.Dim));
            header.With(14, MasterSwitch());
            return header;
        }

        private VisualElement MasterSwitch() {
            var on = Settings.MasterEnabled;
            var plate = new SlantPlate(on ? C.Orange : C.Well, 26 / 3f) {
                tooltip = "Master switch for every module.",
                style = { height = 26, flexShrink = 0 },
            };
            var knob = new VisualElement { style = { width = 10, height = 10, backgroundColor = on ? C.Tag : new Color(0.42f, 0.42f, 0.42f) } };
            var label = Ui.Text(on ? "ON" : "OFF", 14, on ? C.Tag : C.Dim, FontStyle.BoldAndItalic);
            if (on) plate.With(6, label, knob);
            else plate.With(6, knob, label);
            Ui.Clickable(plate, () => {
                Settings.MasterEnabled = !Settings.MasterEnabled;
                if (Settings.MasterEnabled && Bootstrap.Compat == null) Bootstrap.Initialize();
                Rebuild();
            });
            return plate;
        }

        private VisualElement StatusLine() {
            var compat = Bootstrap.Compat;
            string text;
            Color color;
            var shape = StatusMark.Shape.Dash;
            var warning = false;
            if (!Settings.MasterEnabled) {
                text = "Fury++ is off. Avatars bake with stock VRCFury.";
                color = C.Dim;
            } else if (compat == null) {
                text = Bootstrap.DisabledReason == null
                    ? "Fury++ hasn't started yet."
                    : "Fury++ is inactive: " + Bootstrap.DisabledReason;
                color = C.Dim;
            } else if (compat.BlockReason != null) {
                text = $"Optimizations are off for VRCFury {compat.PackageVersion}. {compat.BlockReason} "
                       + "Avatars bake with stock VRCFury.";
                color = C.Yellow;
                shape = StatusMark.Shape.Alert;
                warning = true;
            } else if (compat.IsNewerThanTested) {
                text = $"VRCFury {compat.PackageVersion} is newer than {Versions.TestedVrcfury}, the last version tested. "
                       + "Modules whose VRCFury code changed turn themselves off.";
                color = C.PurpleInk;
                shape = StatusMark.Shape.Alert;
            } else {
                text = compat.IsTestedVersion
                    ? $"Running with VRCFury {compat.PackageVersion}."
                    : $"Running with VRCFury {compat.PackageVersion} (tested up to {Versions.TestedVrcfury}).";
                color = C.Green;
                shape = StatusMark.Shape.Check;
            }

            var line = Ui.Row();
            line.style.flexShrink = 0;
            line.style.backgroundColor = warning ? C.WarnGround : C.Strip;
            Ui.Pad(line, 9, 16);
            Ui.Border(line, C.Line, top: false, sides: false);
            var label = Ui.Text(text, 13, warning ? C.WarnInk : C.Ink);
            label.style.flexShrink = 1;
            line.With(8, new StatusMark(shape, color), label, Ui.Spacer());

            var installed = ModuleRegistry.All.Count(ModuleRegistry.IsActive);
            if (compat != null) line.With(8, Mono(Ui.Text($"{installed}/{ModuleRegistry.All.Length} modules", 11, C.Dim)));
            return line;
        }

        private VisualElement PendingChangeLine() {
            var line = Ui.Row();
            line.style.flexShrink = 0;
            line.style.backgroundColor = C.WarnGround;
            Ui.Pad(line, 8, 16);
            Ui.Border(line, C.Line, top: false, sides: false);
            var label = Ui.Text(OnlineChecks.PendingChange, 12, C.WarnInk);
            label.style.flexShrink = 1;
            return line.With(10, label, Ui.Spacer(),
                Ui.Button("Reload scripts", "Apply the downloaded blocklist now.", EditorUtility.RequestScriptReload));
        }

        // ---- Last bake ----------------------------------------------------------------------

        private VisualElement LastBakeSection() {
            var section = Ui.Column();
            Ui.Pad(section, 16, 16);
            section.style.paddingBottom = 14;

            var picker = new ObjectField { objectType = typeof(AvatarDescriptor), allowSceneObjects = true, value = estimateTarget };
            picker.style.width = 190;
            picker.style.marginLeft = picker.style.marginRight = 0;
            picker.RegisterValueChangedCallback(change => {
                estimateTarget = change.newValue as AvatarDescriptor;
                SessionState.SetString(TargetKey,
                    estimateTarget == null ? "" : GlobalObjectId.GetGlobalObjectIdSlow(estimateTarget).ToString());
            });
            var analyze = Ui.Button("Analyze",
                "Counts synced bits and FX layers on the picked avatar, before baking.",
                () => {
                    if (estimateTarget == null) return;
                    analysis = Estimators.Analyze(estimateTarget);
                    Rebuild();
                });
            section.Add(Ui.Row().With(8, Ui.Eyebrow("Last bake"), Ui.Spacer(), Ui.Text("Avatar", 12, C.Dim), picker, analyze));

            var last = BakeHistory.LastBake;
            var stock = BakeHistory.StockBaseline;
            var comparable = last.HasValue && stock.HasValue && stock.Value.Avatar == last.Value.Avatar;

            var headline = Ui.Row();
            headline.style.alignItems = Align.FlexEnd;
            headline.style.flexWrap = Wrap.Wrap;
            var big = Ui.Text(last.HasValue ? FormatMs(last.Value.TotalMs) : "—", 46, C.Bright, FontStyle.Bold);
            if (last.HasValue) big.tooltip = $"{AvatarLeaf(last.Value.Avatar)} · {last.Value.Date}";
            headline.Add(big);
            if (comparable) {
                var saved = stock.Value.TotalMs - last.Value.TotalMs;
                headline.With(12, saved > 0
                    ? Mono(Ui.Text($"−{FormatMs(saved)} vs stock", 13, C.Green, FontStyle.Bold))
                    : Ui.Text("no gain vs stock", 12, C.Dim));
                if (saved > 0) {
                    headline.With(10, Mono(Ui.Text($"{stock.Value.TotalMs / last.Value.TotalMs:0.0}× faster", 13, C.Dim)));
                }
            } else if (!last.HasValue) {
                headline.With(12, Ui.Text(stock.HasValue ? "Baseline recorded. Bake to compare." : "Enter play mode or upload to time a bake.", 12, C.Dim));
            }
            section.With(12, headline);

            if (comparable) {
                var max = Math.Max(stock.Value.TotalMs, last.Value.TotalMs);
                section.With(12, ComparisonRow("VRCFury", stock.Value.TotalMs, max, C.Orange, C.Red));
                section.With(6, ComparisonRow("Fury++", last.Value.TotalMs, max, C.Purple, C.Green));
            }

            section.With(12, BakeHistory.BenchmarkPending ? BenchmarkArmed() : BenchmarkRow(stock, last, comparable));
            return section;
        }

        private static VisualElement ComparisonRow(string name, double ms, double max, Color bar, Color ink) {
            var label = Ui.Text(name, 12, C.Dim);
            label.style.width = 64;
            var value = Mono(Ui.Text(FormatMs(ms), 12, ink));
            value.style.width = 56;
            value.style.unityTextAlign = TextAnchor.MiddleRight;
            return Ui.Row().With(10, label, Ui.Bar(8, ((float)(ms / max), bar)), value);
        }

        private VisualElement BenchmarkRow(BakeHistory.Record? stock, BakeHistory.Record? last, bool comparable) {
            var canBenchmark = ModuleRegistry.IsOn(ProfilingModule.Instance);
            var button = Ui.Tag("Benchmark", 26, 13);
            button.tooltip = canBenchmark
                ? "Runs your next bake with every Fury++ module off (the profiler stays on to measure) and records "
                  + "the stock VRCFury time as the baseline."
                : $"Turn on “{ProfilingModule.Instance?.DisplayName ?? "Profile every bake"}” in the Extras tab first.";
            if (canBenchmark) {
                Ui.Clickable(button, () => {
                    BakeHistory.BenchmarkPending = true;
                    Rebuild();
                });
            } else {
                button.style.opacity = 0.5f;
            }
            // The comparison above already says the baseline fits this avatar.
            var note = !stock.HasValue
                ? "Benchmark runs one bake with every module off and records it as the baseline."
                : comparable
                    ? null
                    : last.HasValue
                        ? $"Baseline is from {AvatarLeaf(stock.Value.Avatar)}. Benchmark {AvatarLeaf(last.Value.Avatar)} to compare."
                        : $"Baseline is from {AvatarLeaf(stock.Value.Avatar)}.";
            var row = Ui.Row().With(10, button);
            if (note == null) return row;
            var text = Ui.Text(note, 12, C.Dim);
            text.style.flexShrink = 1;
            return row.With(10, text);
        }

        private VisualElement BenchmarkArmed() {
            var row = Ui.Row();
            row.style.backgroundColor = C.Card;
            Ui.Pad(row, 8, 12);
            Ui.Border(row, C.Line);
            var text = Ui.Text("Benchmark armed: the next bake runs with every module off and records stock VRCFury's time.", 12);
            text.style.flexShrink = 1;
            return row.With(10,
                new VisualElement { style = { width = 10, height = 10, backgroundColor = C.Orange, flexShrink = 0 } },
                text, Ui.Spacer(),
                Ui.Button("Cancel", "Disarm the benchmark.", () => {
                    BakeHistory.BenchmarkPending = false;
                    Rebuild();
                }));
        }

        private VisualElement ProjectionCards() {
            var cards = Ui.Row();
            cards.style.alignItems = Align.Stretch;
            cards.style.paddingLeft = cards.style.paddingRight = 16;
            cards.style.paddingBottom = 16;

            var a = analysis;
            var sync = Card("Synced bits");
            if (a is Estimators.Result result && result.SyncedBits >= 0) {
                sync.With(6,
                    Figure(result.SyncedBits.ToString(), $"/ {result.MaxBits}"),
                    Ui.Bar(4, ((float)result.SyncedBits / Mathf.Max(1, result.MaxBits), C.Purple)));
                var reclaimable = Math.Max(0, result.StrippableBits) + Math.Max(0, result.NarrowableInts) * 7;
                sync.With(6, reclaimable > 0
                    ? Mono(Ui.Text($"−{reclaimable} bits reclaimable", 11, C.Green))
                    : Ui.Text("nothing to reclaim", 11, C.Dim));
                if (reclaimable > 0) sync[sync.childCount - 1].tooltip = "Un-sync unused parameters and narrow 0/1 Ints (Parameters tab).";
            } else {
                sync.With(6, Figure("—"),
                    Ui.Text(a == null ? "Pick an avatar and press Analyze." : "No expression parameters.", 11, C.Dim));
            }

            var layers = Card("FX layers");
            layers.With(6, Figure(a?.FxLayers >= 0 ? a.Value.FxLayers.ToString() : "—"));
            var merged = DbtConsolidationPass.LastMergedLayers;
            if (merged > 0) {
                layers.With(6, Mono(Ui.Text($"−{merged} {(merged == 1 ? "layer" : "layers")} merged last bake", 11, C.Green)));
            } else if (a?.FxLayers > 1) {
                var consolidation = DbtConsolidationModule.Instance;
                layers.With(6, Ui.Text(ModuleRegistry.IsOn(consolidation)
                    ? "Eligible layers merge into one blendtree at bake."
                    : $"“{consolidation?.DisplayName}” (Quality tab) can combine eligible ones.", 11, C.Dim));
            } else if (a == null) {
                layers.With(6, Ui.Text("Pick an avatar and press Analyze.", 11, C.Dim));
            }
            return cards.With(10, sync, layers);
        }

        private static VisualElement Card(string title) {
            var card = Ui.Column();
            card.style.flexGrow = 1;
            card.style.flexBasis = 0;
            card.style.backgroundColor = C.Card;
            Ui.Pad(card, 10, 12);
            Ui.Border(card, C.Line, radius: 3);
            card.Add(Ui.Eyebrow(title));
            return card;
        }

        /** A card's number, with an optional dimmer "out of" part after it. */
        private static VisualElement Figure(string value, string outOf = null) {
            var figure = Ui.Row();
            figure.style.alignItems = Align.FlexEnd;
            figure.Add(Ui.Text(value, 24, C.Bright, FontStyle.Bold));
            if (outOf == null) return figure;
            var rest = Ui.Text(outOf, 15, C.Dim, FontStyle.Bold);
            rest.style.paddingBottom = 2;
            return figure.With(6, rest);
        }

        // ---- Bake breakdown -----------------------------------------------------------------

        private struct PhaseRow {
            internal string Name;
            /** -1 when the phase only ran in the stock benchmark. */
            internal double NewMs;
            /** -1 when there is no comparable baseline or the phase is new. */
            internal double StockMs;
            internal double Max => Math.Max(NewMs, StockMs);
        }

        private VisualElement BreakdownSection() {
            var last = BakeHistory.LastBake;
            var stock = BakeHistory.StockBaseline;
            // The baseline overlays when it is for the same avatar as the last bake, or is the only record.
            var stockUsable = stock.HasValue && (!last.HasValue || stock.Value.Avatar == last.Value.Avatar);
            var newPhases = last.HasValue ? BakeHistory.LastPhases() : new List<(string Name, double Ms)>();
            var basePhases = stockUsable ? BakeHistory.StockPhases() : new List<(string Name, double Ms)>();
            if (newPhases.Count == 0 && basePhases.Count == 0) return null;

            var section = Ui.Column();
            section.style.paddingLeft = section.style.paddingRight = 16;
            section.style.paddingBottom = 16;

            var open = SessionState.GetBool(BreakdownKey, true);
            var toggle = Ui.Row().With(6, new Disclosure(open), Ui.Text("Breakdown", 13, C.Ink, FontStyle.Bold));
            Ui.Clickable(toggle, () => {
                SessionState.SetBool(BreakdownKey, !open);
                Rebuild();
            });
            section.Add(Ui.Row().With(12, toggle, Ui.Spacer(), Legend(C.Orange, "VRCFury"), Legend(C.Purple, "Fury++")));
            if (!open) return section;

            var rows = MergePhases(newPhases, basePhases);
            // The recorder keeps phases down to 1 ms; only show the ones worth reading.
            rows.RemoveAll(row => row.Max < 25.0);
            var compare = newPhases.Count > 0 && basePhases.Count > 0;
            if (compare) {
                // Show wins only. Phases the baseline never measured have nothing to compare with,
                // and slower phases are usually work a module moved elsewhere; the totals above and
                // the console report carry the full picture. The 1.005 tolerance keeps jitter-level
                // ties visible as "unchanged" whichever way they fell.
                var wins = rows.Where(row => row.StockMs >= 0 && (row.NewMs < 0 || row.NewMs < row.StockMs * 1.005)).ToList();
                if (wins.Count > 0) rows = wins;
                else compare = false;
            }
            if (rows.Count == 0) return section;
            if (compare) {
                var note = Ui.Text("Phases Fury++ sped up. Full report: Extras → Print last bake report.", 11, C.Dim);
                note.style.marginTop = 4;
                section.Add(note);
            }

            var scale = rows.Max(row => row.Max);
            var gap = 6;
            foreach (var group in rows.GroupBy(row => CategoryOf(row.Name)).OrderByDescending(g => g.Sum(row => row.Max))) {
                var band = Ui.Eyebrow(group.Key);
                band.style.backgroundColor = new Color(0.19f, 0.19f, 0.19f);
                Ui.Pad(band, 3, 6);
                section.With(gap, band);
                gap = 4;
                foreach (var row in group.OrderByDescending(r => r.Max)) section.Add(PhaseLine(row, scale, compare));
            }
            return section;
        }

        private static VisualElement Legend(Color color, string name) {
            return Ui.Row().With(5, new VisualElement { style = { width = 8, height = 8, backgroundColor = color } },
                Ui.Text(name, 11, C.Dim));
        }

        private static VisualElement PhaseLine(PhaseRow row, double scale, bool compare) {
            var line = Ui.Row();
            Ui.Pad(line, 5, 6);
            // Square-root scale keeps small phases visible while preserving order.
            float? Fraction(double ms) => ms > 0 ? Mathf.Sqrt(Mathf.Clamp01((float)(ms / scale))) : (float?)null;
            var bar = Ui.Bar(6, (Fraction(row.StockMs), C.Orange), (Fraction(row.NewMs), C.Purple));
            bar.style.flexGrow = 0;
            bar.style.width = 76;
            var name = Mono(Ui.Text(row.Name, 11));
            name.style.flexGrow = 1;
            name.style.flexShrink = 1;
            name.style.overflow = Overflow.Hidden;
            name.style.whiteSpace = WhiteSpace.NoWrap;
            name.style.textOverflow = TextOverflow.Ellipsis;
            name.tooltip = row.Name;
            line.With(8, bar, name);

            if (!compare || row.StockMs < 0) {
                line.With(8, Value(FormatMs(row.NewMs >= 0 ? row.NewMs : row.StockMs), C.Dim, 120));
                return line;
            }
            line.With(8, Value(FormatMs(row.StockMs), C.Red, 48), Value("→", new Color(0.54f, 0.54f, 0.54f), 14));
            if (row.NewMs < 0) {
                line.With(8, Value("skipped", C.Green, 112));
            } else {
                var percent = (1 - row.NewMs / row.StockMs) * 100;
                line.With(8, Math.Abs(percent) < 0.5
                    ? Value($"{FormatMs(row.NewMs)} unchanged", C.Dim, 112)
                    : percent > 0
                        ? Value($"{FormatMs(row.NewMs)} −{percent:0}%", C.Green, 112)
                        : Value($"{FormatMs(row.NewMs)} +{-percent:0}%", C.Red, 112));
            }
            return line;
        }

        private static Label Value(string text, Color color, float width) {
            var label = Mono(Ui.Text(text, 11, color));
            label.style.width = width;
            label.style.flexShrink = 0;
            label.style.unityTextAlign = TextAnchor.MiddleRight;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            return label;
        }

        private static List<PhaseRow> MergePhases(List<(string Name, double Ms)> newPhases,
            List<(string Name, double Ms)> basePhases) {
            var rows = newPhases.Select(p => new PhaseRow { Name = p.Name, NewMs = p.Ms, StockMs = -1 }).ToList();
            var index = new Dictionary<string, int>();
            for (var i = 0; i < rows.Count; i++) index[rows[i].Name] = i;
            foreach (var (name, ms) in basePhases) {
                if (index.TryGetValue(name, out var i)) {
                    var row = rows[i];
                    row.StockMs = ms;
                    rows[i] = row;
                } else {
                    rows.Add(new PhaseRow { Name = name, NewMs = -1, StockMs = ms });
                }
            }
            return rows;
        }

        private static string CategoryOf(string phase) {
            foreach (var (match, category) in CategoryMap) {
                if (phase.IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0) return category;
            }
            return "Other passes";
        }

        // ---- Modules ------------------------------------------------------------------------

        private VisualElement TabStrip(out Tab current) {
            var index = Mathf.Clamp(SessionState.GetInt(TabKey, 0), 0, Tabs.Length - 1);
            current = Tabs[index];
            var band = Ui.Column();
            Ui.Border(band, C.Line, bottom: false, sides: false);
            band.style.paddingTop = 12;
            band.style.paddingBottom = 6;
            band.style.paddingLeft = band.style.paddingRight = 16;

            var strip = Ui.Row();
            for (var i = 0; i < Tabs.Length; i++) {
                var tabIndex = i;
                var active = i == index;
                var tag = Ui.Tag(Tabs[i].Title, 28, 14, active ? C.Tag : C.Idle, active ? C.Orange : new Color(0.72f, 0.72f, 0.72f));
                tag.style.marginRight = 2;
                Ui.Clickable(tag, () => {
                    SessionState.SetInt(TabKey, tabIndex);
                    Rebuild();
                });
                strip.Add(tag);
            }
            return band.With(8, strip, Ui.Text(current.Note, 12, C.Dim));
        }

        private VisualElement ModuleList(Tab tab) {
            var list = Ui.Column();
            list.style.paddingTop = 12;
            list.style.paddingBottom = 16;
            list.style.paddingLeft = list.style.paddingRight = 16;

            var groups = ModuleRegistry.All
                .Where(module => module.Kind == tab.Kind)
                .GroupBy(module => module.SettingsGroup ?? "Other")
                .OrderBy(group => GroupRank(tab, group.Key)); // stable: unlisted groups keep registry order
            foreach (var group in groups) {
                var section = Ui.Column();
                section.Add(Ui.Heading(group.Key));
                foreach (var module in group) section.Add(ModuleRow(module));
                list.With(14, section);
            }
            if (tab.Kind == ModuleKind.Cosmetic) {
                list.With(14, Diagnostics(), Ui.Row().With(8, Ui.Button("Print last bake report",
                    "Prints the most recent bake report to the Console.", FuryPlusPlusProfilerApi.LogLastReport)));
            }
            return list;
        }

        private static int GroupRank(Tab tab, string title) {
            var index = Array.IndexOf(tab.GroupOrder, title);
            if (index >= 0) return index;
            return title == "Other" ? int.MaxValue : tab.GroupOrder.Length;
        }

        private VisualElement ModuleRow(Module module) {
            var status = ModuleRegistry.GetStatus(module);
            var installed = status.State == ModuleState.Installed;
            var container = Ui.Column();

            var line = Ui.Row();
            line.style.alignItems = Align.FlexStart;
            var toggle = ToggleRow(module.DisplayName, module.Description, Settings.GetModulePref(module), installed, 16, 13,
                () => Settings.SetModuleEnabled(module, !Settings.GetModulePref(module)),
                module.Experimental ? Badge("Experimental", C.Yellow, "Off by default; may change between releases.") : null,
                module.Details);
            toggle.style.flexGrow = 1;
            line.Add(toggle);
            if (!installed) {
                var vrcfury = Bootstrap.Compat?.PackageVersion;
                switch (status.State) {
                    case ModuleState.NotInstalled:
                        line.Add(Badge("Inactive", C.Yellow, "Fury++ is off or hasn't started yet."));
                        break;
                    case ModuleState.Blocked:
                        line.Add(Badge("Blocked", C.Yellow, status.Message));
                        break;
                    default:
                        line.Add(Badge("VRCFury changed", C.Red,
                            $"Turned off: VRCFury {vrcfury} changed code this module patches. ({status.Message})"));
                        break;
                }
            } else if (GainChip(module) is var chip && chip.HasValue && Settings.GetModulePref(module)) {
                var label = Mono(Ui.Text(chip.Value.Text, 11, C.Green, FontStyle.Bold));
                label.tooltip = chip.Value.Tooltip;
                label.style.marginTop = 8;
                label.style.flexShrink = 0;
                label.style.whiteSpace = WhiteSpace.NoWrap;
                line.Add(label);
            }
            container.Add(line);

            var optionsAvailable = installed && Settings.GetModulePref(module);
            foreach (var option in module.Options) {
                var row = ToggleRow(option.Label, option.Description, module.IsOn(option), optionsAvailable, 13, 12,
                    () => Settings.SetOptionEnabled(module, option, !module.IsOn(option)));
                row.style.marginLeft = 21;
                container.Add(row);
            }
            foreach (var option in module.ListOptions) container.Add(ListField(module, option, optionsAvailable));
            if (installed && module.Actions.Count > 0) {
                var actions = Ui.Row();
                actions.style.marginLeft = 27;
                actions.style.marginTop = 2;
                actions.style.marginBottom = 4;
                foreach (var (label, tooltip, run) in module.Actions) actions.With(8, Ui.Button(label, tooltip, run));
                container.Add(actions);
            }
            return container;
        }

        /** A whole-row toggle: slanted checkbox, title and the description underneath. */
        private VisualElement ToggleRow(string title, string description, bool on, bool available, float box, float size,
            Action flip, VisualElement badge = null, string details = null) {
            var row = Ui.Row();
            row.style.alignItems = Align.FlexStart;
            Ui.Pad(row, size >= 13 ? 7 : 4, 6);
            row.style.marginLeft = row.style.marginRight = -6;
            row.style.borderTopLeftRadius = row.style.borderTopRightRadius =
                row.style.borderBottomLeftRadius = row.style.borderBottomRightRadius = 3;
            // Large rows print the description inline, so their tooltip carries the details instead.
            row.tooltip = size >= 13 ? details : description;

            var check = new SlantCheck(box) { On = on, Available = available };
            check.style.marginTop = 1;
            var text = Ui.Column();
            text.style.flexShrink = 1;
            var titleRow = Ui.Row().With(8, Ui.Text(title, size, available ? C.Ink : C.Dim, size >= 13 ? FontStyle.Bold : FontStyle.Normal));
            if (badge != null) {
                badge.style.marginTop = 0;
                titleRow.With(8, badge);
            }
            text.Add(titleRow);
            if (!string.IsNullOrEmpty(description) && size >= 13) text.With(1, Ui.Text(description, 12, C.Dim));
            row.With(10, check, text);

            if (available) {
                Ui.Clickable(row, () => {
                    flip();
                    Rebuild();
                }, C.Hover);
            }
            return row;
        }

        private VisualElement ListField(Module module, ModuleListOption option, bool available) {
            var field = Mono(new TextField { isDelayed = true, value = Settings.GetListOption(module, option), tooltip = option.Description });
            field.style.fontSize = 11;
            // Unity's field style keeps it from shrinking, which pushed it past the row by the label's width.
            field.style.flexGrow = 1;
            field.style.flexShrink = 1;
            field.style.flexBasis = 0;
            field.style.minWidth = 0;
            field.style.marginLeft = field.style.marginRight = 0;
            field.SetEnabled(available);
            field.RegisterValueChangedCallback(change => Settings.SetListOption(module, option, change.newValue));
            var row = Ui.Row().With(8, Ui.Text(option.Label, 12, C.Dim), field);
            row.style.marginLeft = 27;
            row.style.marginTop = 2;
            row.style.marginBottom = 4;
            return row;
        }

        private static VisualElement Badge(string text, Color color, string tooltip) {
            var badge = Mono(Ui.Text(text.ToUpperInvariant(), 10, color));
            badge.tooltip = tooltip ?? "";
            badge.style.marginTop = 8;
            badge.style.flexShrink = 0;
            badge.style.letterSpacing = 0.6f;
            Ui.Pad(badge, 0, 4);
            Ui.Border(badge, new Color(color.r * 0.45f, color.g * 0.45f, color.b * 0.45f), radius: 2);
            return badge;
        }

        private VisualElement Diagnostics() {
            var section = Ui.Column();
            section.Add(Ui.Heading("Diagnostics"));
            section.Add(ToggleRow("Detailed profiling",
                "Times VRCFury's hottest methods on every bake. Takes effect now; turning it off takes effect "
                + "after the next script reload.",
                Settings.DetailedProfiling, true, 16, 13, () => {
                    Settings.DetailedProfiling = !Settings.DetailedProfiling;
                    if (Settings.DetailedProfiling) ProfilePatches.EnsureDetailedTargetsInstalled();
                }));
            return section;
        }

        /** A module's stats must never break the window. */
        private (string Text, string Tooltip)? GainChip(Module module) {
            try {
                return module.ReportGain(analysis);
            } catch {
                return null;
            }
        }

        // ---- Footer -------------------------------------------------------------------------

        private VisualElement Footer() {
            var footer = Ui.Column();
            footer.style.flexShrink = 0;
            footer.style.backgroundColor = C.Raised;
            Ui.Pad(footer, 12, 16);
            Ui.Border(footer, C.Line, bottom: false, sides: false);

            var allowed = Settings.OnlineChecks == true;
            var checks = ToggleRow("GitHub checks",
                "Once per Unity session, check for Fury++ updates and VRCFury versions known to break Fury++. GitHub "
                + "sees your IP address; no avatar data or version information is sent.",
                allowed, true, 13, 12, () => {
                    Settings.OnlineChecks = !allowed;
                    if (!allowed) OnlineChecks.CheckNow();
                });
            checks.style.flexShrink = 0;
            var status = Ui.Text(OnlineChecks.Status, 12, C.Dim);
            status.style.flexShrink = 1;
            var online = Ui.Row().With(10, checks, status, Ui.Spacer());
            var newer = OnlineChecks.NewerRelease;
            if (newer != null) {
                online.With(8, Ui.Button("Release notes", $"Open the Fury++ {newer} release page.",
                    () => Application.OpenURL(OnlineChecks.ReleasesUrl + "/tag/v" + newer), C.FooterButton));
            }
            var checkNow = Ui.Button("Check now", "Checks GitHub now. Doesn't change the GitHub checks setting.",
                OnlineChecks.CheckNow, C.FooterButton);
            checkNow.style.height = 22;
            checkNow.style.paddingLeft = checkNow.style.paddingRight = 8;
            checkNow.SetEnabled(!OnlineChecks.IsChecking);
            online.With(8, checkNow);

            var credit = Ui.Text("Fury++ by VividNightmare", 11, C.PurpleInk);
            credit.tooltip = "https://github.com/VividNightmareUnleashed";
            Ui.Clickable(credit, () => Application.OpenURL("https://github.com/VividNightmareUnleashed"));

            var actions = Ui.Row().With(8,
                Ui.Button("Reset to defaults",
                    "Turns every module and option back to its default and clears your parameter lists.", () => {
                        Settings.RestoreRecommended();
                        if (Bootstrap.Compat == null) Bootstrap.Initialize();
                        Rebuild();
                    }, C.FooterButton),
                Ui.Button("Turn all modules off",
                    "Turns every module off, so you can turn them back on one at a time. The Optimizations switch "
                    + "stays on. This includes “Profile every bake”, so Benchmark needs that back on.", () => {
                        Settings.DisableAllModules();
                        Rebuild();
                    }, C.FooterButton),
                Ui.Spacer(), credit);
            actions.style.flexWrap = Wrap.Wrap;
            return footer.With(10, online, actions);
        }

        // ---- Formatting ---------------------------------------------------------------------

        private static T Mono<T>(T label) where T : VisualElement => Ui.Mono(label);

        private static Texture2D tabIcon;

        /** The dock tab's icon, an orange slash on the black tag, drawn once per script domain. */
        private static Texture2D TabIcon() {
            if (tabIcon != null) return tabIcon;
            // Drawn on a 12-unit grid at 2 px per unit, centered in 32 px (Unity shows it at 16 points).
            const int size = 32;
            const float scale = 2f;
            const float inset = 4f;
            const int samples = 4;
            Vector2[] plate = { new Vector2(3, 1), new Vector2(12, 1), new Vector2(9, 11), new Vector2(0, 11) };
            Vector2[] slash = { new Vector2(4.5f, 3), new Vector2(9.5f, 3), new Vector2(8, 9), new Vector2(3, 9) };
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++) {
                for (var x = 0; x < size; x++) {
                    var sum = Color.clear;
                    for (var sy = 0; sy < samples; sy++) {
                        for (var sx = 0; sx < samples; sx++) {
                            var point = new Vector2(x + (sx + 0.5f) / samples - inset, y + (sy + 0.5f) / samples - inset) / scale;
                            if (Inside(slash, point)) sum += C.Orange;
                            else if (Inside(plate, point)) sum += C.Tag;
                        }
                    }
                    var covered = sum.a;
                    // Texture rows run bottom to top; the drawing's run top to bottom.
                    pixels[(size - 1 - y) * size + x] = covered > 0
                        ? new Color(sum.r / covered, sum.g / covered, sum.b / covered, covered / (samples * samples))
                        : Color.clear;
                }
            }
            tabIcon = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            tabIcon.SetPixels(pixels);
            tabIcon.Apply();
            return tabIcon;
        }

        /** Whether `point` is inside the convex `polygon`. */
        private static bool Inside(Vector2[] polygon, Vector2 point) {
            var sign = 0;
            for (var i = 0; i < polygon.Length; i++) {
                var a = polygon[i];
                var b = polygon[(i + 1) % polygon.Length];
                var cross = (b.x - a.x) * (point.y - a.y) - (b.y - a.y) * (point.x - a.x);
                var side = cross > 0 ? 1 : cross < 0 ? -1 : 0;
                if (side == 0) continue;
                if (sign == 0) sign = side;
                else if (side != sign) return false;
            }
            return true;
        }

        private static AvatarDescriptor RestoreTarget() {
            var raw = SessionState.GetString(TargetKey, "");
            if (string.IsNullOrEmpty(raw) || !GlobalObjectId.TryParse(raw, out var id)) return null;
            return GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as AvatarDescriptor;
        }

        private static string FormatMs(double ms) {
            if (ms >= 60000) {
                var minutes = (int)(ms / 60000);
                return $"{minutes} m {(ms - minutes * 60000) / 1000.0:0} s";
            }
            return ms >= 1000
                ? (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s"
                : ms.ToString("0", CultureInfo.InvariantCulture) + " ms";
        }

        private static string AvatarLeaf(string path) {
            if (string.IsNullOrEmpty(path)) return "unknown avatar";
            return path.Substring(path.LastIndexOf('/') + 1);
        }
    }
}
