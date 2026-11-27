using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace FuryPlusPlus {
    /**
     * Replaces the content of VRCFury's build progress window with FuryProgressView and shows
     * Fury++'s state in it. Cosmetic, so it also runs on blocked VRCFury versions, where its
     * warning is the point. Any error brings back the stock window for the rest of the session.
     */
    internal sealed class ProgressWindowThemeModule : Module<ProgressWindowThemeModule> {
        internal static readonly ModuleOption LiquidBar = new ModuleOption(
            "liquidBar", "Liquid progress fill", true,
            "Animates the progress bar as liquid with waves and sparkles. Off: a flat accent " +
            "color.");

        private static readonly ModuleOption[] AllOptions = { LiquidBar };

        internal override string Id => "progressWindowTheme";
        internal override string DisplayName => "Use the Fury++ progress window";
        internal override ModuleKind Kind => ModuleKind.Cosmetic;
        internal override string SettingsGroup => "Editor visuals";
        internal override string Description =>
            "Replaces VRCFury's build progress window with one that lists the bake's phases as " +
            "they run, with a spinner and live time on the running step. Warns there when " +
            "optimizations are off.";
        internal override string Details =>
            "VRCFury's bake blocks the Editor, so the window updates whenever VRCFury reports " +
            "progress, and mid-phase too with \"Keep the progress bar moving\" on.";

        internal override IReadOnlyList<ModuleOption> Options => AllOptions;

        internal override void Install(Harmony harmony, VrcfuryCompat compat) {
            ProgressWindowThemePatch.Install(harmony, compat);
        }
    }

    internal static class ProgressWindowThemePatch {
        private static bool brokenThisSession;
        /** The open window's model and view; null between bakes. */
        private static BakeProgress progress;
        private static FuryProgressView view;
        private static WeakReference<EditorWindow> viewWindow;

        internal static void Install(Harmony harmony, VrcfuryCompat compat) {
            ProgressWindowCompat.EnsureResolved();
            harmony.Patch(
                ReflectionUtils.Demand(ProgressWindowCompat.Create, "VRCFProgressWindow.Create()"),
                postfix: Hook(nameof(CreatePostfix)));
            // A prefix: Progress() ends by repainting, which must already show the new step.
            harmony.Patch(
                ReflectionUtils.Demand(ProgressWindowCompat.Progress, "VRCFProgressWindow.Progress(float, string)"),
                prefix: Hook(nameof(ProgressPrefix)));
            // Optional: without it, phases are guessed from service names.
            if (ProgressWindowCompat.ActionGetPriority != null) {
                harmony.Patch(compat.ActionCall, prefix: Hook(nameof(ActionPrefix)));
            }
        }

        private static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(ProgressWindowThemePatch), name);

        /** __result is object: the window type is internal to VRCFury. */
        private static void CreatePostfix(object __result) {
            progress = null;
            view = null;
            viewWindow = null;
            if (brokenThisSession) return;
            var module = ProgressWindowThemeModule.Instance;
            // With the master switch off the window still says so; otherwise honor this module's toggle.
            if (!ModuleRegistry.IsOn(module) && Settings.MasterEnabled) return;

            try {
                if (!(__result is EditorWindow window) || window.rootVisualElement == null) return;
                var (warning, subtitle) = Status();
                var thresholds = BakeProgress.PhaseDefinitions
                    .Select(phase => phase.StartsAt == null ? null : ProgressWindowCompat.FeatureOrderValue(phase.StartsAt))
                    .ToArray();
                var model = new BakeProgress(thresholds, ProgressWindowCompat.ActionGetPriority != null);
                var liquid = warning == null && module != null && module.IsOn(ProgressWindowThemeModule.LiquidBar);
                var title = Application.isPlaying ? "Building for play mode" : "Building avatar";
                var newView = new FuryProgressView(model, title, subtitle, warning, liquid);
                newView.Attach(window.rootVisualElement);
                // Same spot as VRCFury's own window: centered on the Editor, 100 px below its top.
                // Reading window.position back is no use here: right after ShowPopup() Unity reports
                // (0, 0) until the next frame, and writing that back pins the window top-left.
                var main = EditorGUIUtility.GetMainWindowPosition();
                window.position = new Rect(main.xMin + (main.width - FuryProgressView.Width) * 0.5f, main.yMin + 100,
                    FuryProgressView.Width, newView.Height);
                progress = model;
                view = newView;
                viewWindow = new WeakReference<EditorWindow>(window);
                ProgressPumpPatch.RegisterWindow(window, newView.Tick);
            } catch (Exception e) {
                Disable(e);
            }
        }

        /** (warning or null, the status line under the title). */
        private static (string Warning, string Subtitle) Status() {
            var compat = Bootstrap.Compat;
            var version = "VRCFury " + (compat?.PackageVersion ?? VrcfuryCompat.LoadedPackageVersion() ?? "");
            if (!Settings.MasterEnabled) {
                return ("Fury++ is off. This bake uses stock VRCFury.", version + " · Fury++ off");
            }
            if (compat == null) {
                return ("Fury++ is inactive: " + (Bootstrap.DisabledReason ?? "it has not started yet."),
                    version + " · Fury++ inactive");
            }
            if (compat.BlockReason != null) {
                return ($"Optimizations are off for {version}. {compat.BlockReason} This bake uses stock VRCFury.",
                    version + " · optimizations off");
            }
            if (BakeHistory.BenchmarkPending) return (null, version + " · benchmark, modules off");
            var on = ModuleRegistry.All.Count(ModuleRegistry.IsOn);
            return (null, $"{version} · {on} {(on == 1 ? "module" : "modules")} on");
        }

        /** The open window, or null (and the view dropped) once VRCFury closed it. */
        private static EditorWindow LiveWindow() {
            if (viewWindow != null && viewWindow.TryGetTarget(out var window) && window != null) return window;
            progress = null;
            view = null;
            viewWindow = null;
            return null;
        }

        private static void ProgressPrefix(object __instance, float __0, string __1) {
            if (view == null) return;
            try {
                var window = LiveWindow();
                if (window == null || !ReferenceEquals(window, __instance)) return;
                progress.Report(__0, __1, System.Diagnostics.Stopwatch.GetTimestamp());
                view.Sync();
                view.Tick();
            } catch (Exception e) {
                Disable(e);
            }
        }

        /** Phases follow VRCFury's FeatureOrder; the first action of a new phase moves the window on. */
        private static void ActionPrefix(object __instance) {
            if (view == null) return;
            try {
                var ordinal = ProgressWindowCompat.PriorityOf(__instance);
                if (!ordinal.HasValue || !progress.EnterPhaseAt(ordinal.Value, System.Diagnostics.Stopwatch.GetTimestamp())) return;
                var window = LiveWindow();
                if (window == null) return;
                view.Sync();
                view.Tick();
                // VRCFury already repainted for this action, under the old phase.
                if (RenderTexture.active == null && ProgressWindowCompat.RepaintImmediately != null) {
                    ProgressWindowCompat.RepaintImmediately.Invoke(window, null);
                }
            } catch (Exception e) {
                Disable(e);
            }
        }

        private static void Disable(Exception e) {
            brokenThisSession = true;
            try {
                view?.Detach();
            } catch {
                // the window may already be gone
            }
            progress = null;
            view = null;
            viewWindow = null;
            Log.Warn("Progress window theme disabled: " + e.Message);
        }
    }

    /**
     * The liquid fill: UI Toolkit mesh drawing inside the stock progress fill. Motion runs on
     * wall-clock time; the editor scheduler repaints it while the editor is responsive and
     * FuryProgressView.Tick during a bake. A draw error degrades it to a flat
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
