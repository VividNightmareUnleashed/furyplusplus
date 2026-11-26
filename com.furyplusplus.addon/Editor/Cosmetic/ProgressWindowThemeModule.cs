using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace FuryPlusPlus {
    /**
     * Themes VRCFury's build progress window and shows Fury++'s state in it. Cosmetic, so it
     * also runs on blocked VRCFury versions, where its warning is the point. Any styling error
     * leaves the stock window for the rest of the session.
     */
    internal sealed class ProgressWindowThemeModule : Module<ProgressWindowThemeModule> {
        internal static readonly ModuleOption LiveTimings = new ModuleOption(
            "liveTimings", "Show live phase timings", true,
            "Adds the running VRCFury phase and its elapsed time to the badge.");

        internal static readonly ModuleOption LiquidBar = new ModuleOption(
            "liquidBar", "Liquid progress fill", true,
            "Animates the progress bar as liquid with waves and sparkles. Off: a flat accent " +
            "color.");

        private static readonly ModuleOption[] AllOptions = { LiquidBar, LiveTimings };

        internal override string Id => "progressWindowTheme";
        internal override string DisplayName => "Theme the progress window";
        internal override ModuleKind Kind => ModuleKind.Cosmetic;
        internal override string SettingsGroup => "Editor visuals";
        internal override string Description =>
            "Themes VRCFury's build progress window and shows Fury++'s status there, including a " +
            "warning when optimizations are off.";

        internal override IReadOnlyList<ModuleOption> Options => AllOptions;

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            ProgressWindowThemePatch.Install(harmony);
        }
    }

    internal static class ProgressWindowThemePatch {
        private static readonly Color Accent = new Color(0.72f, 0.30f, 1f);
        private static readonly Color WarnBg = new Color(0.36f, 0.29f, 0f);
        private static readonly Color WarnText = new Color(1f, 0.84f, 0.31f);

        private static readonly ConditionalWeakTable<EditorWindow, Label> Badges =
            new ConditionalWeakTable<EditorWindow, Label>();
        private static readonly ConditionalWeakTable<EditorWindow, LiquidFillElement> Liquids =
            new ConditionalWeakTable<EditorWindow, LiquidFillElement>();

        private static bool brokenThisSession;

        // Taken once per bake in CreatePostfix; ProgressPostfix runs for every phase.
        private static int activeCountSnapshot;
        private static bool liveTimingsSnapshot;

        internal static void Install(Harmony harmony) {
            ProgressWindowCompat.EnsureResolved();
            harmony.Patch(
                ReflectionUtils.Demand(ProgressWindowCompat.Create, "VRCFProgressWindow.Create()"),
                postfix: new HarmonyMethod(typeof(ProgressWindowThemePatch), nameof(CreatePostfix)));
            harmony.Patch(
                ReflectionUtils.Demand(ProgressWindowCompat.Progress, "VRCFProgressWindow.Progress(float, string)"),
                postfix: new HarmonyMethod(typeof(ProgressWindowThemePatch), nameof(ProgressPostfix)));
        }

        /** __result is object: the window type is internal to VRCFury. */
        private static void CreatePostfix(object __result) {
            if (brokenThisSession) return;
            var module = ProgressWindowThemeModule.Instance;
            // With the master switch off the window still says so; otherwise honor this module's toggle.
            if (!ModuleRegistry.IsOn(module) && Settings.MasterEnabled) return;
            liveTimingsSnapshot = module != null && module.IsOn(ProgressWindowThemeModule.LiveTimings);

            try {
                if (!(__result is EditorWindow window)) return;
                var root = window.rootVisualElement;
                if (root == null) return;

                var (text, warn) = Status();
                var frame = warn ? WarnText : Accent;
                root.style.borderTopWidth = root.style.borderBottomWidth =
                    root.style.borderLeftWidth = root.style.borderRightWidth = 2;
                root.style.borderTopColor = root.style.borderBottomColor =
                    root.style.borderLeftColor = root.style.borderRightColor = frame;

                // Unity sizes the fill to the progress fraction, so the liquid clips to it for free.
                var fill = root.Q(className: "unity-progress-bar__progress");
                if (fill != null && !warn) {
                    if (module != null && module.IsOn(ProgressWindowThemeModule.LiquidBar)) {
                        fill.style.backgroundColor = LiquidFillElement.BaseColor;
                        fill.style.overflow = Overflow.Hidden;
                        var liquid = new LiquidFillElement();
                        fill.Add(liquid);
                        Liquids.Remove(window);
                        Liquids.Add(window, liquid);
                        ProgressPumpPatch.RegisterWindow(window);
                    } else {
                        fill.style.backgroundColor = Accent;
                    }
                }

                var badge = new Label(text) {
                    style = {
                        unityTextAlign = TextAnchor.MiddleCenter,
                        fontSize = 10,
                        paddingTop = 3, paddingBottom = 3, paddingLeft = 6, paddingRight = 6,
                        whiteSpace = WhiteSpace.Normal,
                        color = warn ? WarnText : Accent,
                    }
                };
                if (warn) {
                    badge.style.backgroundColor = WarnBg;
                    badge.style.unityFontStyleAndWeight = FontStyle.Bold;
                }
                root.Add(badge);

                if (!warn) {
                    Badges.Remove(window);
                    Badges.Add(window, badge);
                }
            } catch (Exception e) {
                brokenThisSession = true;
                Log.Warn("Progress window theme disabled: " + e.Message);
            }
        }

        private static (string Text, bool Warn) Status() {
            var compat = Bootstrap.Compat;
            if (!Settings.MasterEnabled) return ("FuryPlusPlus disabled (master switch).", true);
            if (compat == null) return ("FuryPlusPlus inactive: " + (Bootstrap.DisabledReason ?? "not initialized"), true);
            if (compat.BlockReason != null) return ("FuryPlusPlus optimizations off: " + compat.BlockReason, true);
            activeCountSnapshot = ModuleRegistry.All.Count(ModuleRegistry.IsOn);
            return (BadgeText(null), false);
        }

        private static string BadgeText((string Key, double ElapsedMs)? current) {
            var text = $"FuryPlusPlus — {activeCountSnapshot} modules active";
            return current == null ? text : $"{text}  •  {current.Value.Key} {current.Value.ElapsedMs:F0} ms";
        }

        private static void ProgressPostfix(object __instance) {
            if (brokenThisSession) return;
            try {
                if (!(__instance is EditorWindow window)) return;
                // A synchronous bake blocks the editor scheduler, so each Progress() call
                // advances the liquid animation instead.
                if (Liquids.TryGetValue(window, out var liquid)) liquid.MarkDirtyRepaint();
                if (liveTimingsSnapshot && Badges.TryGetValue(window, out var badge)) {
                    badge.text = BadgeText(ProfilePatches.CurrentAction());
                }
            } catch (Exception e) {
                brokenThisSession = true;
                Log.Warn("Progress window theme disabled: " + e.Message);
            }
        }
    }

    /**
     * The liquid fill: UI Toolkit mesh drawing inside the stock progress fill. Motion runs on
     * wall-clock time; the editor scheduler repaints it while the editor is responsive and
     * ProgressPostfix (plus ProgressPump) during a bake. A draw error degrades it to a flat
     * gradient for good.
     */
    internal sealed class LiquidFillElement : VisualElement {
        /** Painted behind the liquid by the fill element itself. */
        internal static readonly Color BaseColor = new Color(0.12f, 0.03f, 0.21f);

        private static readonly Color BodyTop = new Color(0.63f, 0.28f, 0.96f);
        private static readonly Color BodyBottom = new Color(0.33f, 0.08f, 0.58f);
        private static readonly Color WaveBright = new Color(0.84f, 0.47f, 1f, 0.42f);
        private static readonly Color WaveBrightClear = new Color(0.84f, 0.47f, 1f, 0f);
        private static readonly Color WaveWhite = new Color(1f, 1f, 1f, 0.10f);
        private static readonly Color WaveWhiteClear = new Color(1f, 1f, 1f, 0f);
        private static readonly Color CrestColor = new Color(1f, 0.93f, 1f, 0.60f);
        private static readonly Color CrestClear = new Color(1f, 0.93f, 1f, 0f);
        private static readonly Color StreakTop = new Color(1f, 1f, 1f, 0.13f);
        private static readonly Color StreakBottom = new Color(1f, 1f, 1f, 0.03f);
        private static readonly Color GlowColor = new Color(0.97f, 0.80f, 1f);

        private bool broken;

        internal LiquidFillElement() {
            pickingMode = PickingMode.Ignore;
            style.position = Position.Absolute;
            style.left = style.top = style.right = style.bottom = 0;
            style.overflow = Overflow.Hidden;
            generateVisualContent += OnGenerateVisualContent;
            // Keeps it moving while the editor idles, e.g. at the upload prompt.
            schedule.Execute(MarkDirtyRepaint).Every(33);
        }

        private void OnGenerateVisualContent(MeshGenerationContext context) {
            var area = contentRect;
            if (area.width < 2f || area.height < 2f) return;
            if (!broken) {
                try {
                    Draw(context, area.width, area.height);
                    return;
                } catch (Exception) {
                    broken = true;
                }
            }
            Quad(context, new Rect(0, 0, area.width, area.height), BodyTop, BodyTop, BodyBottom, BodyBottom);
        }

        private static void Draw(MeshGenerationContext context, float width, float height) {
            // Wrapped to keep float precision over long sessions; every animation is periodic.
            var time = (float)(EditorApplication.timeSinceStartup % 3600.0);
            float Front(float x) => Surface(x, time, height, height * 0.30f, height * 0.13f, 46f, 2.6f, 0f);
            float Back(float x) => Surface(x, time, height, height * 0.20f, height * 0.10f, 73f, -1.9f, 2.1f);

            Quad(context, new Rect(0, 0, width, height), BodyTop, BodyTop, BodyBottom, BodyBottom);
            Strip(context, width, x => (Front(x), height), WaveBright, WaveBrightClear);
            Strip(context, width, x => (Back(x), height), WaveWhite, WaveWhiteClear);
            Strip(context, width, x => {
                var y = Front(x);
                return (y, Mathf.Min(y + 2.4f, height));
            }, CrestColor, CrestClear);
            Streak(context, height, time, width + 90f);
            Sparkles(context, width, height, time);
            EdgeGlow(context, width, height, time);
        }

        private static float Surface(float x, float time, float height, float level, float amplitude,
            float wavelength, float speed, float phase) {
            var y = level + amplitude * Mathf.Sin(x / wavelength * (2f * Mathf.PI) - time * speed + phase);
            return Mathf.Clamp(y, 0.5f, height);
        }

        /** A horizontal band whose top and bottom edges follow `edges(x)`, shaded top to bottom. */
        private static void Strip(MeshGenerationContext context, float width, Func<float, (float Top, float Bottom)> edges,
            Color top, Color bottom) {
            var segments = Mathf.Clamp((int)(width / 7f), 8, 120);
            var mesh = context.Allocate((segments + 1) * 2, segments * 6);
            for (var i = 0; i <= segments; i++) {
                var x = width * i / segments;
                var (y0, y1) = edges(x);
                mesh.SetNextVertex(new Vertex { position = new Vector3(x, y0, Vertex.nearZ), tint = top });
                mesh.SetNextVertex(new Vertex { position = new Vector3(x, y1, Vertex.nearZ), tint = bottom });
            }
            for (var i = 0; i < segments; i++) {
                var a = (ushort)(i * 2);
                mesh.SetNextIndex(a);
                mesh.SetNextIndex((ushort)(a + 2));
                mesh.SetNextIndex((ushort)(a + 1));
                mesh.SetNextIndex((ushort)(a + 2));
                mesh.SetNextIndex((ushort)(a + 3));
                mesh.SetNextIndex((ushort)(a + 1));
            }
        }

        /** A slanted specular band drifting left to right. */
        private static void Streak(MeshGenerationContext context, float height, float time, float cycle) {
            var x = time * 55f % cycle - 45f;
            Poly4(context,
                new Vector2(x, 0), new Vector2(x + 18f, 0),
                new Vector2(x + 10f, height), new Vector2(x - 8f, height),
                StreakTop, StreakTop, StreakBottom, StreakBottom);
        }

        /** Glints drifting with the flow; each twinkles on its own spiky rhythm. */
        private static void Sparkles(MeshGenerationContext context, float width, float height, float time) {
            if (width < 20f) return;
            for (var i = 0; i < 9; i++) {
                var seed = Frac(i * 0.618034f + 0.271f);
                var seedB = Frac(i * 0.754877f + 0.113f);
                var x = (seed * width + time * (6f + 10f * seedB)) % width;
                var y = height * (0.30f + 0.60f * seedB) + Mathf.Sin(time * 0.9f + i * 1.7f) * height * 0.06f;
                var twinkle = Mathf.Pow(0.5f + 0.5f * Mathf.Sin(time * (2.1f + 2.9f * seed) + i * 2.399f), 6f);
                Star(context, new Vector2(x, y), (1.4f + 2.6f * twinkle) * (0.7f + 0.6f * seedB), 0.05f + 0.85f * twinkle);
            }
        }

        /** Four-point star: bright core fading to transparent tips. */
        private static void Star(MeshGenerationContext context, Vector2 center, float size, float alpha) {
            var core = new Color(1f, 0.96f, 1f, alpha);
            var waistColor = new Color(0.95f, 0.75f, 1f, alpha * 0.5f);
            var tipColor = new Color(0.95f, 0.75f, 1f, 0f);
            var waist = size * 0.22f;
            var points = new[] {
                (0f, 0f, core),
                (0f, -size, tipColor), (waist, -waist, waistColor),
                (size, 0f, tipColor), (waist, waist, waistColor),
                (0f, size, tipColor), (-waist, waist, waistColor),
                (-size, 0f, tipColor), (-waist, -waist, waistColor),
            };
            var mesh = context.Allocate(9, 24);
            foreach (var (dx, dy, tint) in points) {
                mesh.SetNextVertex(new Vertex { position = new Vector3(center.x + dx, center.y + dy, Vertex.nearZ), tint = tint });
            }
            for (var k = 1; k <= 8; k++) {
                mesh.SetNextIndex(0);
                mesh.SetNextIndex((ushort)k);
                mesh.SetNextIndex((ushort)(k == 8 ? 1 : k + 1));
            }
        }

        /** A pulsing bright pour front on the leading edge. */
        private static void EdgeGlow(MeshGenerationContext context, float width, float height, float time) {
            var pulse = 0.75f + 0.25f * Mathf.Sin(time * 5.2f);
            var glowWidth = Mathf.Min(9f, width);
            var inner = new Color(GlowColor.r, GlowColor.g, GlowColor.b, 0f);
            var outer = new Color(GlowColor.r, GlowColor.g, GlowColor.b, 0.55f * pulse);
            Quad(context, new Rect(width - glowWidth, 0, glowWidth, height), inner, outer, outer, inner);
            var line = new Color(1f, 0.95f, 1f, 0.85f * pulse);
            Quad(context, new Rect(width - 1.5f, 0, 1.5f, height), line, line, line, line);
        }

        private static void Quad(MeshGenerationContext context, Rect rect,
            Color topLeft, Color topRight, Color bottomRight, Color bottomLeft) {
            Poly4(context,
                new Vector2(rect.xMin, rect.yMin), new Vector2(rect.xMax, rect.yMin),
                new Vector2(rect.xMax, rect.yMax), new Vector2(rect.xMin, rect.yMax),
                topLeft, topRight, bottomRight, bottomLeft);
        }

        private static void Poly4(MeshGenerationContext context, Vector2 a, Vector2 b, Vector2 c, Vector2 d,
            Color colorA, Color colorB, Color colorC, Color colorD) {
            var mesh = context.Allocate(4, 6);
            mesh.SetNextVertex(new Vertex { position = new Vector3(a.x, a.y, Vertex.nearZ), tint = colorA });
            mesh.SetNextVertex(new Vertex { position = new Vector3(b.x, b.y, Vertex.nearZ), tint = colorB });
            mesh.SetNextVertex(new Vertex { position = new Vector3(c.x, c.y, Vertex.nearZ), tint = colorC });
            mesh.SetNextVertex(new Vertex { position = new Vector3(d.x, d.y, Vertex.nearZ), tint = colorD });
            foreach (var index in new ushort[] { 0, 1, 2, 0, 2, 3 }) mesh.SetNextIndex(index);
        }

        private static float Frac(float value) => value - Mathf.Floor(value);
    }
}
