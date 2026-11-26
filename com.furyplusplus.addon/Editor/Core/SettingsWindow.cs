using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;
using AvatarDescriptor = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor;

namespace FuryPlusPlus {
    /**
     * Tools > FuryPlusPlus > Settings. Can open before Bootstrap ran or without VRCFury, so it
     * renders from ModuleRegistry.GetStatus. Every number shown is measured during a bake or
     * projected from the picked avatar by Estimators; an empty spot means "no data yet".
     */
    internal class SettingsWindow : EditorWindow {
        private const string TabKey = "FuryPlusPlus.SettingsTab";
        private const string BreakdownKey = "FuryPlusPlus.BakeBreakdown";
        private const string AdvancedKey = "FuryPlusPlus.AdvancedOpen";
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
                Kind = ModuleKind.Speed, Title = "Build speed",
                Note = "Faster bakes with identical output. Use Benchmark above for a before/after.",
                GroupOrder = new[] { "Armature & links", "Controllers & animation", "SPS", "Play-mode iteration" },
            },
            new Tab {
                Kind = ModuleKind.Quality, Title = "Quality",
                Note = "Changes the bake output: fewer animator layers, fewer sync bits.",
                GroupOrder = new[] { "Animator layers", "Animation clips", "Parameter compressor (sync bits)" },
            },
            new Tab {
                Kind = ModuleKind.Pass, Title = "Passes",
                Note = "SDK preprocessor passes that run on the finished avatar.",
                GroupOrder = new[] { "Synced parameters" },
            },
            new Tab {
                Kind = ModuleKind.Cosmetic, Title = "Extras",
                Note = "Editor visuals and diagnostics. Never affects the bake output.",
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

        /** VRCFury's own orange marks the stock baseline; purple is the Fury++ accent. */
        private static readonly Color StockOrange = new Color(1f, 0.5f, 0f);
        private static readonly Color FuryPurple = new Color(0.72f, 0.30f, 1f);

        private static GUIStyle gainStyle, miniWrapStyle, valueStyle, deltaStyle;
        private static GUIStyle redRightStyle, greenRightStyle, miniRightStyle, footerStyle;
        private static GUIContent infoIcon;
        private static Color gaugeBack, zebraTint, bandTint;

        private Vector2 scroll;
        // Serialized to survive script reloads; SessionState re-resolves it after play mode.
        [SerializeField] private AvatarDescriptor estimateTarget;
        private bool autoPickedTarget;
        private Estimators.Result? analysis;
        private string lastStatus;

        // Bake history is parsed once per recorded bake, not per GUI event.
        private int bakeCacheVersion = -1;
        private BakeHistory.Record? lastBake;
        private BakeHistory.Record? stockBaseline;
        private List<(string Name, double Ms)> lastPhases;
        private List<(string Name, double Ms)> stockPhases;

        internal static void Open() {
            var window = GetWindow<SettingsWindow>(utility: false, title: "FuryPlusPlus", focus: true);
            window.minSize = new Vector2(480, 420);
            window.Show();
        }

        private void OnInspectorUpdate() {
            if (lastStatus == OnlineChecks.Status) return;
            lastStatus = OnlineChecks.Status;
            Repaint();
        }

        private static GUIStyle Colored(GUIStyle source, Color color, TextAnchor? alignment = null) {
            var style = new GUIStyle(source);
            if (alignment.HasValue) style.alignment = alignment.Value;
            style.normal.textColor = style.hover.textColor = color;
            return style;
        }

        private static void EnsureStyles() {
            if (gainStyle != null) return;
            var pro = EditorGUIUtility.isProSkin;
            var green = pro ? new Color(0.45f, 0.86f, 0.45f) : new Color(0f, 0.45f, 0f);
            var red = pro ? new Color(0.94f, 0.50f, 0.45f) : new Color(0.72f, 0.11f, 0.11f);
            gainStyle = Colored(EditorStyles.miniLabel, green, TextAnchor.MiddleRight);
            miniWrapStyle = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };
            valueStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 15 };
            deltaStyle = Colored(miniWrapStyle, green);
            redRightStyle = Colored(EditorStyles.miniLabel, red, TextAnchor.MiddleRight);
            greenRightStyle = Colored(EditorStyles.miniLabel, green, TextAnchor.MiddleRight);
            miniRightStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };
            footerStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter };
            footerStyle.hover.textColor = EditorStyles.linkLabel.normal.textColor;
            var ink = pro ? Color.white : Color.black;
            gaugeBack = new Color(ink.r, ink.g, ink.b, pro ? 0.08f : 0.12f);
            zebraTint = new Color(ink.r, ink.g, ink.b, 0.03f);
            bandTint = new Color(ink.r, ink.g, ink.b, pro ? 0.06f : 0.07f);
            infoIcon = new GUIContent(EditorGUIUtility.IconContent("console.infoicon.sml").image,
                "Projections describe the un-baked avatar.\n"
                + "Bake times vary with editor state: compare benchmark and normal bakes back-to-back.");
        }

        private void OnGUI() {
            EnsureStyles();
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.Space();
            DrawStatus();
            DrawOnlineChecks();
            EditorGUILayout.Space();
            DrawHeader();
            EditorGUILayout.Space();
            DrawMasterControls();
            EditorGUILayout.Space();
            DrawAdvanced();
            EditorGUILayout.EndScrollView();
            DrawFooter();
        }

        // ---- Status and online checks ------------------------------------------------

        private static void DrawStatus() {
            var compat = Bootstrap.Compat;
            if (compat == null) {
                EditorGUILayout.HelpBox(Bootstrap.DisabledReason == null
                    ? "FuryPlusPlus has not initialized yet."
                    : "FuryPlusPlus inactive: " + Bootstrap.DisabledReason, MessageType.Warning);
            } else if (compat.BlockReason != null) {
                EditorGUILayout.HelpBox($"Optimizations are off for VRCFury {compat.PackageVersion}. {compat.BlockReason} "
                    + "Avatars bake with stock VRCFury.", MessageType.Warning);
            } else if (compat.IsNewerThanTested) {
                EditorGUILayout.HelpBox($"VRCFury {compat.PackageVersion} is newer than {Versions.TestedVrcfury}, the last "
                    + "version Fury++ was tested with. Each module checks the VRCFury code it patches and turns itself "
                    + "off if that code changed. If a bake misbehaves, turn Fury++ off and report it.", MessageType.Info);
            } else {
                EditorGUILayout.HelpBox($"Running with VRCFury {compat.PackageVersion}.", MessageType.Info);
            }

            if (OnlineChecks.PendingChange != null) {
                using (new EditorGUILayout.HorizontalScope()) {
                    EditorGUILayout.HelpBox(OnlineChecks.PendingChange, MessageType.Warning);
                    if (GUILayout.Button("Reload scripts", GUILayout.Width(110), GUILayout.Height(38))) {
                        EditorUtility.RequestScriptReload();
                    }
                }
            }
        }

        private static void DrawOnlineChecks() {
            var allowed = Settings.OnlineChecks == true;
            var toggled = EditorGUILayout.ToggleLeft(new GUIContent("Check GitHub for updates and VRCFury problems",
                "Once per Unity session. GitHub sees your IP address; no avatar data or version information is sent."),
                allowed);
            if (toggled != allowed) {
                Settings.OnlineChecks = toggled;
                if (toggled) OnlineChecks.CheckNow();
            }
            using (new EditorGUILayout.HorizontalScope()) {
                GUILayout.Label(OnlineChecks.Status, EditorStyles.wordWrappedMiniLabel);
                GUILayout.FlexibleSpace();
                var newer = OnlineChecks.NewerRelease;
                if (newer != null && GUILayout.Button("Release notes", EditorStyles.miniButton)) {
                    Application.OpenURL(OnlineChecks.ReleasesUrl + "/tag/v" + newer);
                }
                using (new EditorGUI.DisabledScope(OnlineChecks.IsChecking)) {
                    if (GUILayout.Button("Check now", EditorStyles.miniButton)) OnlineChecks.CheckNow();
                }
            }
        }

        // ---- Master switch and module tabs ---------------------------------------------

        private static void DrawMasterControls() {
            var master = EditorGUILayout.ToggleLeft(
                new GUIContent("Enable FuryPlusPlus", "Master switch for every module."), Settings.MasterEnabled);
            if (master != Settings.MasterEnabled) {
                Settings.MasterEnabled = master;
                if (master && Bootstrap.Compat == null) Bootstrap.Initialize();
            }
            using (new EditorGUILayout.HorizontalScope()) {
                if (GUILayout.Button("Restore recommended", GUILayout.Width(160))) {
                    Settings.RestoreRecommended();
                    if (Bootstrap.Compat == null) Bootstrap.Initialize();
                }
                if (GUILayout.Button("Disable all optimizations", GUILayout.Width(180))) {
                    Settings.DisableAllModules();
                }
            }
        }

        private void DrawAdvanced() {
            using (new EditorGUI.DisabledScope(!Settings.MasterEnabled)) {
                var open = SessionState.GetBool(AdvancedKey, false);
                var nowOpen = EditorGUILayout.Foldout(open, new GUIContent("⚠ Advanced",
                    "Every optimization, grouped by kind. The defaults are the recommended setup."), true);
                if (nowOpen != open) SessionState.SetBool(AdvancedKey, nowOpen);
                if (!nowOpen) return;

                var tab = Mathf.Clamp(SessionState.GetInt(TabKey, 0), 0, Tabs.Length - 1);
                var newTab = GUILayout.Toolbar(tab, Tabs.Select(t => t.Title).ToArray());
                if (newTab != tab) SessionState.SetInt(TabKey, newTab);
                EditorGUILayout.Space(2);
                DrawTab(Tabs[newTab]);
            }
        }

        private void DrawTab(Tab tab) {
            EditorGUILayout.LabelField(tab.Note, miniWrapStyle);
            EditorGUILayout.Space(4);

            var groups = ModuleRegistry.All
                .Where(module => module.Kind == tab.Kind)
                .GroupBy(module => module.SettingsGroup ?? "Other")
                .OrderBy(group => GroupRank(tab, group.Key)); // stable: unlisted groups keep registry order
            foreach (var group in groups) {
                EditorGUILayout.LabelField(group.Key, EditorStyles.boldLabel);
                foreach (var module in group) DrawModule(module);
                EditorGUILayout.Space(6);
            }
            if (tab.Kind == ModuleKind.Cosmetic) DrawDiagnostics();
        }

        private static int GroupRank(Tab tab, string title) {
            var index = Array.IndexOf(tab.GroupOrder, title);
            if (index >= 0) return index;
            return title == "Other" ? int.MaxValue : tab.GroupOrder.Length;
        }

        private void DrawModule(Module module) {
            var status = ModuleRegistry.GetStatus(module);
            var installed = status.State == ModuleState.Installed;

            using (new EditorGUILayout.HorizontalScope()) {
                using (new EditorGUI.DisabledScope(!installed)) {
                    var content = new GUIContent(module.DisplayName, module.Description);
                    var enabled = Settings.GetModulePref(module);
                    var toggled = EditorGUILayout.ToggleLeft(content, enabled,
                        GUILayout.Width(EditorStyles.label.CalcSize(content).x + 22f));
                    if (toggled != enabled) Settings.SetModuleEnabled(module, toggled);
                }
                GUILayout.FlexibleSpace();
                if (!installed) {
                    GUILayout.Label(new GUIContent("— " + StateLabel(status.State), status.Message ?? ""),
                        EditorStyles.miniLabel);
                } else {
                    var chip = GainChip(module);
                    if (chip.HasValue) GUILayout.Label(new GUIContent(chip.Value.Text, chip.Value.Tooltip), gainStyle);
                }
            }

            if (module.Options.Count > 0 || module.ListOptions.Count > 0) {
                using (new EditorGUI.IndentLevelScope())
                using (new EditorGUI.DisabledScope(!installed)) {
                    foreach (var option in module.Options) {
                        var value = module.IsOn(option);
                        var toggled = EditorGUILayout.ToggleLeft(new GUIContent(option.Label, option.Description), value);
                        if (toggled != value) Settings.SetOptionEnabled(module, option, toggled);
                    }
                    foreach (var option in module.ListOptions) {
                        var value = Settings.GetListOption(module, option);
                        var updated = EditorGUILayout.DelayedTextField(new GUIContent(option.Label, option.Description), value);
                        if (updated != value) Settings.SetListOption(module, option, updated);
                    }
                }
            }

            if (installed) module.DrawExtraSettings();
        }

        private static string StateLabel(ModuleState state) {
            switch (state) {
                case ModuleState.NotInstalled: return "not installed";
                case ModuleState.Blocked: return "blocked";
                default: return "failed";
            }
        }

        /** A module's stats must never break the window. */
        private (string Text, string Tooltip)? GainChip(Module module) {
            try {
                return module.ReportGain(analysis);
            } catch {
                return null;
            }
        }

        private static void DrawDiagnostics() {
            EditorGUILayout.LabelField("Diagnostics", EditorStyles.boldLabel);
            var detailed = EditorGUILayout.ToggleLeft(new GUIContent("Detailed profiling",
                    "Times VRCFury's hottest internals per bake. Installs immediately; turning it off "
                    + "removes the extra patches at the next script reload."),
                Settings.DetailedProfiling);
            if (detailed != Settings.DetailedProfiling) {
                Settings.DetailedProfiling = detailed;
                if (detailed) ProfilePatches.EnsureDetailedTargetsInstalled();
            }
            if (GUILayout.Button("Log last profile report", GUILayout.Width(180))) {
                FuryPlusPlusProfilerApi.LogLastReport();
            }
        }

        private static void DrawFooter() {
            const string url = "https://github.com/VividNightmareUnleashed";
            var content = new GUIContent($"FuryPlusPlus {Versions.FuryPlusPlus} — by vividnightmare", url);
            var line = GUILayoutUtility.GetRect(content, footerStyle);
            var size = footerStyle.CalcSize(content);
            var rect = new Rect(line.x + (line.width - size.x) / 2f, line.y, size.x, line.height);
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.Link);
            if (GUI.Button(rect, content, footerStyle)) Application.OpenURL(url);
            EditorGUILayout.Space(2);
        }

        // ---- Header: avatar analysis cards and measured bake times -----------------------

        private void RefreshBakeHistory() {
            if (bakeCacheVersion == BakeHistory.Version) return;
            bakeCacheVersion = BakeHistory.Version;
            lastBake = BakeHistory.LastBake;
            stockBaseline = BakeHistory.StockBaseline;
            lastPhases = BakeHistory.LastPhases();
            stockPhases = BakeHistory.StockPhases();
        }

        private void DrawHeader() {
            RefreshBakeHistory();
            if (estimateTarget == null && !autoPickedTarget) {
                autoPickedTarget = true;
                estimateTarget = RestoreTarget() ?? FindObjectOfType<AvatarDescriptor>();
            }
            using (new EditorGUILayout.HorizontalScope()) {
                var picked = (AvatarDescriptor)EditorGUILayout.ObjectField(estimateTarget, typeof(AvatarDescriptor), true);
                if (picked != estimateTarget) {
                    estimateTarget = picked;
                    SessionState.SetString(TargetKey,
                        picked == null ? "" : GlobalObjectId.GetGlobalObjectIdSlow(picked).ToString());
                }
                using (new EditorGUI.DisabledScope(estimateTarget == null)) {
                    if (GUILayout.Button("Analyze", GUILayout.Width(80))) analysis = Estimators.Analyze(estimateTarget);
                }
                GUILayout.Label(infoIcon, GUILayout.Width(20));
            }
            EditorGUILayout.Space(2);

            var cardWidth = Mathf.Max(106f, (position.width - 42f) / 3f);
            using (new EditorGUILayout.HorizontalScope()) {
                DrawSyncCard(cardWidth);
                DrawFxLayersCard(cardWidth);
                DrawLastBakeCard(cardWidth);
            }

            if (BakeHistory.BenchmarkPending) {
                using (new EditorGUILayout.HorizontalScope()) {
                    EditorGUILayout.HelpBox("Benchmark armed: the next bake runs without FuryPlusPlus modules "
                        + "and records the stock VRCFury time as the baseline.", MessageType.Info);
                    if (GUILayout.Button("Cancel", GUILayout.Width(60), GUILayout.Height(38))) {
                        BakeHistory.BenchmarkPending = false;
                    }
                }
            }

            DrawBakeBreakdown();
        }

        private static AvatarDescriptor RestoreTarget() {
            var raw = SessionState.GetString(TargetKey, "");
            if (string.IsNullOrEmpty(raw) || !GlobalObjectId.TryParse(raw, out var id)) return null;
            return GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as AvatarDescriptor;
        }

        private static EditorGUILayout.VerticalScope Card(float width, string title) {
            var scope = new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(width), GUILayout.MinHeight(80));
            GUILayout.Label(title, EditorStyles.miniLabel);
            return scope;
        }

        private static void DrawGauge(float fraction) {
            var rect = GUILayoutUtility.GetRect(10f, 6f, GUILayout.ExpandWidth(true));
            rect.height = 4f;
            EditorGUI.DrawRect(rect, gaugeBack);
            if (fraction <= 0f) return;
            rect.width = Mathf.Max(2f, rect.width * Mathf.Clamp01(fraction));
            EditorGUI.DrawRect(rect, FuryPurple);
        }

        private void DrawSyncCard(float width) {
            using (Card(width, "Sync budget")) {
                if (analysis is Estimators.Result a && a.SyncedBits >= 0) {
                    GUILayout.Label($"{a.SyncedBits} / {a.MaxBits} bits", valueStyle);
                    DrawGauge((float)a.SyncedBits / Mathf.Max(1, a.MaxBits));
                    var reclaimable = Math.Max(0, a.StrippableBits) + Math.Max(0, a.NarrowableInts) * 7;
                    if (reclaimable > 0) {
                        GUILayout.Label(new GUIContent($"-{reclaimable} bits reclaimable",
                            "Strip unused synced parameters + narrow 0/1 Ints (Passes tab)."), deltaStyle);
                    } else {
                        GUILayout.Label("nothing to reclaim", miniWrapStyle);
                    }
                } else {
                    GUILayout.Label("—", valueStyle);
                    GUILayout.Label(analysis == null ? "press Analyze" : "no expression parameters", miniWrapStyle);
                }
                GUILayout.FlexibleSpace();
            }
        }

        private void DrawFxLayersCard(float width) {
            using (Card(width, "FX layers")) {
                var a = analysis;
                GUILayout.Label(a?.FxLayers >= 0 ? a.Value.FxLayers.ToString() : "—", valueStyle);
                var merged = DbtConsolidationPass.LastMergedLayers;
                if (merged > 0) {
                    GUILayout.Label(new GUIContent($"-{merged} merged last bake",
                        "Direct-blendtree layers consolidated into one during the last bake."), deltaStyle);
                } else if (a?.FxLayers > 1) {
                    GUILayout.Label(new GUIContent("→ blendtree at bake",
                        "Eligible toggle layers collapse into one direct-blendtree layer (Quality tab); "
                        + "the merge count is measured per bake."), miniWrapStyle);
                } else if (a == null) {
                    GUILayout.Label("press Analyze", miniWrapStyle);
                }
                GUILayout.FlexibleSpace();
            }
        }

        private void DrawLastBakeCard(float width) {
            using (Card(width, "Last bake")) {
                if (lastBake is BakeHistory.Record last) {
                    GUILayout.Label(new GUIContent(FormatMs(last.TotalMs), $"{AvatarLeaf(last.Avatar)} — {last.Date}"), valueStyle);
                    if (stockBaseline is BakeHistory.Record stock && stock.Avatar == last.Avatar) {
                        var saved = stock.TotalMs - last.TotalMs;
                        GUILayout.Label(saved > 0
                            ? new GUIContent($"-{FormatMs(saved)} vs stock",
                                $"{FormatMs(last.TotalMs)} with FuryPlusPlus vs {FormatMs(stock.TotalMs)} stock, "
                                + $"{stock.TotalMs / last.TotalMs:0.0}× faster. Baseline recorded {stock.Date}.")
                            : new GUIContent("no gain vs stock",
                                $"Stock baseline {FormatMs(stock.TotalMs)} ({stock.Date}). Bake times vary; "
                                + "compare back-to-back bakes."),
                            saved > 0 ? deltaStyle : miniWrapStyle);
                    }
                } else {
                    GUILayout.Label("—", valueStyle);
                    GUILayout.Label(stockBaseline is BakeHistory.Record stock
                        ? new GUIContent("baseline recorded — bake to compare",
                            $"Stock VRCFury: {FormatMs(stock.TotalMs)} on {AvatarLeaf(stock.Avatar)} ({stock.Date}). "
                            + "The next normal bake becomes the FuryPlusPlus side of the comparison.")
                        : new GUIContent("run a bake"), miniWrapStyle);
                }
                GUILayout.FlexibleSpace();
                if (BakeHistory.BenchmarkPending) return;
                var canBenchmark = ModuleRegistry.IsOn(ProfilingModule.Instance);
                using (new EditorGUI.DisabledScope(!canBenchmark)) {
                    if (GUILayout.Button(new GUIContent("Benchmark", canBenchmark
                            ? "Runs your next bake with every FuryPlusPlus module off (the profiler stays on to "
                              + "measure) and records the stock VRCFury time as the baseline."
                            : "Needs the bake profiler installed and enabled (Extras tab)."),
                            EditorStyles.miniButton)) {
                        BakeHistory.BenchmarkPending = true;
                    }
                }
            }
        }

        // ---- Bake breakdown ---------------------------------------------------------------

        private struct PhaseRow {
            internal string Name;
            /** -1 when the phase only ran in the stock benchmark. */
            internal double NewMs;
            /** -1 when there is no comparable baseline or the phase is new. */
            internal double StockMs;
            internal double Max => Math.Max(NewMs, StockMs);
        }

        private static string CategoryOf(string phase) {
            foreach (var (match, category) in CategoryMap) {
                if (phase.IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0) return category;
            }
            return "Other passes";
        }

        private void DrawBakeBreakdown() {
            // The baseline overlays when it is for the same avatar as the last bake, or is the only record.
            var stockUsable = stockBaseline.HasValue
                              && (!lastBake.HasValue || stockBaseline.Value.Avatar == lastBake.Value.Avatar);
            var newPhases = lastBake.HasValue ? lastPhases : new List<(string Name, double Ms)>();
            var basePhases = stockUsable ? stockPhases : new List<(string Name, double Ms)>();
            if (newPhases.Count == 0 && basePhases.Count == 0) return;

            var open = SessionState.GetBool(BreakdownKey, false);
            var nowOpen = EditorGUILayout.Foldout(open,
                newPhases.Count > 0 ? "Last bake breakdown" : "Benchmark breakdown", true);
            if (nowOpen != open) SessionState.SetBool(BreakdownKey, nowOpen);
            if (!nowOpen) return;

            var rows = MergePhases(newPhases, basePhases);
            // The recorder keeps phases down to 1 ms; only show the ones worth reading.
            rows.RemoveAll(row => row.Max < 25.0);
            if (rows.Count == 0) return;

            var compare = newPhases.Count > 0 && basePhases.Count > 0;
            if (compare) {
                // Show wins only. Phases the baseline never measured have nothing to compare with,
                // and slower phases are usually work a module moved elsewhere; the totals in the
                // header and the console report carry the full picture. The 1.005 tolerance keeps
                // jitter-level ties visible as "unchanged" whichever way they fell.
                var wins = rows.Where(row => row.StockMs >= 0 && (row.NewMs < 0 || row.NewMs < row.StockMs * 1.005)).ToList();
                if (wins.Count > 0) rows = wins;
                else compare = false;
            }

            var scale = rows.Max(row => row.Max);
            foreach (var group in rows.GroupBy(row => CategoryOf(row.Name)).OrderByDescending(g => g.Sum(row => row.Max))) {
                var headerRect = EditorGUILayout.BeginHorizontal();
                if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(headerRect, bandTint);
                GUILayout.Space(2);
                GUILayout.Label(group.Key, EditorStyles.miniBoldLabel);
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();
                var odd = false;
                foreach (var row in group.OrderByDescending(r => r.Max)) {
                    DrawPhaseRow(row, scale, compare, odd);
                    odd = !odd;
                }
                EditorGUILayout.Space(3);
            }

            using (new EditorGUILayout.HorizontalScope()) {
                GUILayout.Space(4);
                LegendSwatch(StockOrange, !stockBaseline.HasValue
                    ? new GUIContent("VRCFury (Benchmark to record)",
                        "Press Benchmark: one bake runs without FuryPlusPlus and its phase times overlay here in orange.")
                    : !stockUsable
                        ? new GUIContent($"VRCFury (baseline: {AvatarLeaf(stockBaseline.Value.Avatar)})",
                            "The baseline was recorded on a different avatar. Press Benchmark to record this one.")
                        : new GUIContent("VRCFury"));
                GUILayout.Space(12);
                LegendSwatch(FuryPurple, newPhases.Count > 0
                    ? new GUIContent("Fury++")
                    : new GUIContent("Fury++ (bake to record)", "Run a normal bake to overlay its phase times in purple."));
                GUILayout.FlexibleSpace();
                GUILayout.Label("Full report: Extras → Log last profile report.", EditorStyles.miniLabel);
            }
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

        private void DrawPhaseRow(PhaseRow row, double scale, bool compare, bool odd) {
            var rowRect = EditorGUILayout.BeginHorizontal();
            if (odd && Event.current.type == EventType.Repaint) EditorGUI.DrawRect(rowRect, zebraTint);
            GUILayout.Space(16);
            var bar = GUILayoutUtility.GetRect(64f, 14f, GUILayout.Width(64f));
            bar.y += 5f;
            bar.height = 5f;
            EditorGUI.DrawRect(bar, gaugeBack);
            if (scale > 0) {
                DrawBar(bar, row.StockMs, scale, StockOrange);
                DrawBar(bar, row.NewMs, scale, FuryPurple);
            }
            GUILayout.Space(6);
            GUILayout.Label(row.Name, EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();

            if (!compare) {
                GUILayout.Label(FormatMs(row.NewMs >= 0 ? row.NewMs : row.StockMs), miniRightStyle, GUILayout.Width(120f));
            } else if (row.StockMs < 0) {
                GUILayout.Label(GUIContent.none, redRightStyle, GUILayout.Width(52f));
                GUILayout.Label(GUIContent.none, EditorStyles.centeredGreyMiniLabel, GUILayout.Width(16f));
                GUILayout.Label(FormatMs(row.NewMs), miniRightStyle, GUILayout.Width(120f));
            } else {
                GUILayout.Label(new GUIContent(FormatMs(row.StockMs), "stock VRCFury"), redRightStyle, GUILayout.Width(52f));
                GUILayout.Label("→", EditorStyles.centeredGreyMiniLabel, GUILayout.Width(16f));
                if (row.NewMs < 0) {
                    GUILayout.Label(new GUIContent("skipped", "This phase does not run with FuryPlusPlus."),
                        greenRightStyle, GUILayout.Width(120f));
                } else {
                    DrawSpeedDelta(row.NewMs, row.StockMs);
                }
            }
            EditorGUILayout.EndHorizontal();
        }

        /** Square-root scale keeps small phases visible while preserving order; exact numbers are in the columns. */
        private static void DrawBar(Rect rect, double ms, double scale, Color color) {
            if (ms <= 0) return;
            rect.width = Mathf.Max(2f, rect.width * Mathf.Sqrt(Mathf.Clamp01((float)(ms / scale))));
            EditorGUI.DrawRect(rect, color);
        }

        private static void LegendSwatch(Color color, GUIContent label) {
            var rect = GUILayoutUtility.GetRect(8f, 14f, GUILayout.Width(8f));
            rect.y += 3f;
            rect.height = 8f;
            EditorGUI.DrawRect(rect, color);
            GUILayout.Space(4);
            GUILayout.Label(label, EditorStyles.miniLabel);
        }

        private void DrawSpeedDelta(double newMs, double stockMs) {
            GUIContent content;
            GUIStyle style;
            var percent = stockMs > 0 ? (1 - newMs / stockMs) * 100 : 0;
            if (stockMs <= 0) {
                content = new GUIContent(FormatMs(newMs));
                style = miniRightStyle;
            } else if (Math.Abs(percent) < 0.5) {
                content = new GUIContent($"{FormatMs(newMs)} (unchanged)", "Within run-to-run jitter of the stock baseline.");
                style = miniRightStyle;
            } else if (newMs < stockMs) {
                content = new GUIContent($"{FormatMs(newMs)} ({percent:0}% faster)", $"-{FormatMs(stockMs - newMs)} vs stock VRCFury");
                style = greenRightStyle;
            } else {
                content = new GUIContent($"{FormatMs(newMs)} ({-percent:0}% slower)", "Bake times vary run to run; small phases jitter.");
                style = redRightStyle;
            }
            GUILayout.Label(content, style, GUILayout.Width(120f));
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
