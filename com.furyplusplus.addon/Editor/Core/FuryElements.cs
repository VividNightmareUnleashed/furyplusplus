using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace FuryPlusPlus {
    /** The settings window's palette, taken from VRCFury's inspector header and gizmos. */
    internal static class FuryColors {
        internal static readonly Color Tag = Hex(0x0D0D0D);
        internal static readonly Color Orange = Hex(0xFF8000);
        internal static readonly Color Purple = Hex(0xB84DFF);
        internal static readonly Color PurpleInk = Hex(0xCF8CFF);
        internal static readonly Color Green = Hex(0x7BE07B);
        internal static readonly Color Red = Hex(0xF28B82);
        internal static readonly Color Yellow = Hex(0xFFCC33);
        internal static readonly Color Window = Hex(0x383838);
        internal static readonly Color Raised = Hex(0x2B2B2B);
        internal static readonly Color Strip = Hex(0x303030);
        internal static readonly Color Card = Hex(0x2E2E2E);
        internal static readonly Color Well = Hex(0x222222);
        internal static readonly Color Line = Hex(0x1A1A1A);
        internal static readonly Color Hair = Hex(0x4A4A4A);
        internal static readonly Color Idle = Hex(0x3A3A3A);
        internal static readonly Color Hover = Hex(0x3E3E3E);
        internal static readonly Color Button = Hex(0x4A4A4A);
        internal static readonly Color FooterButton = Hex(0x3C3C3C);
        internal static readonly Color ButtonHover = Hex(0x454545);
        internal static readonly Color Ink = Hex(0xD6D6D6);
        internal static readonly Color Bright = Hex(0xF2F2F2);
        internal static readonly Color Dim = Hex(0xA8A8A8);
        internal static readonly Color WarnGround = Hex(0x3A3220);
        internal static readonly Color WarnInk = Hex(0xEFE6CC);

        private static Color Hex(int rgb) {
            return new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f);
        }
    }

    /**
     * A parallelogram leaning right, like VRCFury's inspector header tag. Children sit on it;
     * horizontal padding should be at least `run` so text clears the slanted edges.
     */
    internal sealed class SlantPlate : VisualElement {
        private Color fill;
        private readonly float run;

        internal SlantPlate(Color fill, float run) {
            this.fill = fill;
            this.run = run;
            style.flexDirection = FlexDirection.Row;
            style.alignItems = Align.Center;
            style.paddingLeft = style.paddingRight = run + 4;
            generateVisualContent += Draw;
        }

        internal Color Fill {
            set {
                fill = value;
                MarkDirtyRepaint();
            }
        }

        private void Draw(MeshGenerationContext context) {
            var width = layout.width;
            var height = layout.height;
            if (width <= run * 2 || height <= 0) return;
            var painter = context.painter2D;
            painter.fillColor = fill;
            painter.BeginPath();
            painter.MoveTo(new Vector2(run, 0));
            painter.LineTo(new Vector2(width, 0));
            painter.LineTo(new Vector2(width - run, height));
            painter.LineTo(new Vector2(0, height));
            painter.ClosePath();
            painter.Fill();
        }
    }

    /** The slanted checkbox: orange with a check when on, a hollow outline when off. */
    internal sealed class SlantCheck : VisualElement {
        private bool on;
        private bool available = true;

        internal SlantCheck(float size) {
            style.width = size + 1;
            style.height = size;
            style.flexShrink = 0;
            generateVisualContent += Draw;
        }

        internal bool On {
            set {
                on = value;
                MarkDirtyRepaint();
            }
        }

        internal bool Available {
            set {
                available = value;
                MarkDirtyRepaint();
            }
        }

        private void Draw(MeshGenerationContext context) {
            var width = layout.width;
            var height = layout.height;
            var run = height * 0.25f;
            var painter = context.painter2D;
            Parallelogram(painter, 0, 0, width, height, run,
                on && available ? FuryColors.Orange : available ? new Color(0.54f, 0.54f, 0.54f) : new Color(0.36f, 0.36f, 0.36f));
            if (!on || !available) {
                Parallelogram(painter, 2, 2, width - 4, height - 4, run * 0.8f, available ? new Color(0.15f, 0.15f, 0.15f) : new Color(0.17f, 0.17f, 0.17f));
                return;
            }
            painter.strokeColor = FuryColors.Tag;
            painter.lineWidth = Mathf.Max(1.5f, height * 0.12f);
            painter.lineCap = LineCap.Round;
            painter.lineJoin = LineJoin.Round;
            painter.BeginPath();
            painter.MoveTo(new Vector2(width * 0.30f, height * 0.52f));
            painter.LineTo(new Vector2(width * 0.45f, height * 0.72f));
            painter.LineTo(new Vector2(width * 0.72f, height * 0.30f));
            painter.Stroke();
        }

        private static void Parallelogram(Painter2D painter, float x, float y, float width, float height, float run, Color color) {
            painter.fillColor = color;
            painter.BeginPath();
            painter.MoveTo(new Vector2(x + run, y));
            painter.LineTo(new Vector2(x + width, y));
            painter.LineTo(new Vector2(x + width - run, y + height));
            painter.LineTo(new Vector2(x, y + height));
            painter.ClosePath();
            painter.Fill();
        }
    }

    /** The status line's mark: a ring around a check (running), a dash (off) or an exclamation mark (warning). */
    internal sealed class StatusMark : VisualElement {
        internal enum Shape { Check, Dash, Alert }

        private readonly Shape shape;
        private readonly Color color;

        internal StatusMark(Shape shape, Color color) {
            this.shape = shape;
            this.color = color;
            style.width = style.height = 14;
            style.flexShrink = 0;
            generateVisualContent += Draw;
        }

        private void Draw(MeshGenerationContext context) {
            var painter = context.painter2D;
            painter.strokeColor = color;
            painter.lineWidth = 1.5f;
            painter.lineCap = LineCap.Round;
            painter.lineJoin = LineJoin.Round;
            painter.BeginPath();
            painter.Arc(new Vector2(7, 7), 6, Angle.Degrees(0), Angle.Degrees(360));
            painter.Stroke();
            painter.BeginPath();
            switch (shape) {
                case Shape.Check:
                    painter.MoveTo(new Vector2(4, 7.2f));
                    painter.LineTo(new Vector2(6, 9.2f));
                    painter.LineTo(new Vector2(10, 4.8f));
                    break;
                case Shape.Dash:
                    painter.MoveTo(new Vector2(4.5f, 7));
                    painter.LineTo(new Vector2(9.5f, 7));
                    break;
                default:
                    painter.MoveTo(new Vector2(7, 3.9f));
                    painter.LineTo(new Vector2(7, 7.4f));
                    break;
            }
            painter.Stroke();
            if (shape != Shape.Alert) return;
            painter.fillColor = color;
            painter.BeginPath();
            painter.Arc(new Vector2(7, 10), 0.95f, Angle.Degrees(0), Angle.Degrees(360));
            painter.Fill();
        }
    }

    /** A filled triangle that points right when its section is closed and down when it is open. */
    internal sealed class Disclosure : VisualElement {
        private readonly bool open;

        internal Disclosure(bool open) {
            this.open = open;
            style.width = style.height = 10;
            style.flexShrink = 0;
            generateVisualContent += Draw;
        }

        private void Draw(MeshGenerationContext context) {
            var painter = context.painter2D;
            painter.fillColor = FuryColors.Dim;
            painter.BeginPath();
            if (open) {
                painter.MoveTo(new Vector2(1.5f, 3));
                painter.LineTo(new Vector2(8.5f, 3));
                painter.LineTo(new Vector2(5, 7));
            } else {
                painter.MoveTo(new Vector2(3, 1.5f));
                painter.LineTo(new Vector2(7, 5));
                painter.LineTo(new Vector2(3, 8.5f));
            }
            painter.ClosePath();
            painter.Fill();
        }
    }

    /** Small layout and styling helpers shared by the settings and progress windows. */
    internal static class Ui {
        private const string MonoFontName = "Consolas";
        private static Font monoFont;
        private static bool monoFontLoaded;

        /** Sets the OS monospace font for times and VRCFury keys; keeps the Editor font when it is missing. */
        internal static T Mono<T>(T element) where T : VisualElement {
            if (!monoFontLoaded) {
                monoFontLoaded = true;
                try {
                    if (Array.IndexOf(Font.GetOSInstalledFontNames(), MonoFontName) >= 0) {
                        monoFont = Font.CreateDynamicFontFromOSFont(MonoFontName, 12);
                    }
                } catch {
                    monoFont = null;
                }
            }
            if (monoFont != null) element.style.unityFont = monoFont;
            return element;
        }

        internal static VisualElement Row() =>
            new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };

        /** Adds children with `gap` pixels between them, along the parent's direction. */
        internal static T With<T>(this T parent, float gap, params VisualElement[] children) where T : VisualElement {
            var row = parent.style.flexDirection == FlexDirection.Row;
            foreach (var child in children) {
                if (child == null) continue;
                if (parent.childCount > 0) {
                    if (row) child.style.marginLeft = gap;
                    else child.style.marginTop = gap;
                }
                parent.Add(child);
            }
            return parent;
        }

        internal static VisualElement Column() => new VisualElement { style = { flexDirection = FlexDirection.Column } };

        internal static VisualElement Spacer() => new VisualElement { style = { flexGrow = 1 } };

        internal static Label Text(string text, float size = 12, Color? color = null, FontStyle weight = FontStyle.Normal) {
            return new Label(text) {
                style = {
                    fontSize = size,
                    color = color ?? FuryColors.Ink,
                    unityFontStyleAndWeight = weight,
                    whiteSpace = WhiteSpace.Normal,
                    marginLeft = 0, marginRight = 0, paddingLeft = 0, paddingRight = 0,
                },
            };
        }

        /** Small uppercase section label. */
        internal static Label Eyebrow(string text) {
            var label = Text(text.ToUpperInvariant(), 11, FuryColors.Dim, FontStyle.Bold);
            label.style.letterSpacing = 0.9f;
            return label;
        }

        /** Group heading: eyebrow text followed by a hairline. */
        internal static VisualElement Heading(string text) {
            var row = Row();
            row.style.marginBottom = 4;
            row.Add(Eyebrow(text));
            row.Add(new VisualElement {
                style = { flexGrow = 1, height = 1, marginLeft = 8, backgroundColor = FuryColors.Hair },
            });
            return row;
        }

        /** The slanted black tag with orange display text. */
        internal static SlantPlate Tag(string text, float height, float size, Color? fill = null, Color? ink = null) {
            var plate = new SlantPlate(fill ?? FuryColors.Tag, height / 3f) { style = { height = height, flexShrink = 0 } };
            var label = Text(text.ToUpperInvariant(), size, ink ?? FuryColors.Orange, FontStyle.BoldAndItalic);
            label.style.letterSpacing = 0.5f;
            plate.Add(label);
            return plate;
        }

        /** A plain button; `ground` is its resting color (the footer's are darker). */
        internal static Button Button(string text, string tooltip, Action onClick, Color? ground = null) {
            var resting = ground ?? FuryColors.Button;
            var button = new Button(onClick) {
                text = text,
                tooltip = tooltip,
                style = {
                    height = 24,
                    marginLeft = 0, marginRight = 0, marginTop = 0, marginBottom = 0,
                    paddingLeft = 10, paddingRight = 10,
                    fontSize = 12,
                    backgroundColor = resting,
                    color = FuryColors.Ink,
                    borderTopWidth = 1, borderBottomWidth = 1, borderLeftWidth = 1, borderRightWidth = 1,
                    borderTopColor = FuryColors.Line, borderBottomColor = FuryColors.Line,
                    borderLeftColor = FuryColors.Line, borderRightColor = FuryColors.Line,
                    borderTopLeftRadius = 3, borderTopRightRadius = 3, borderBottomLeftRadius = 3, borderBottomRightRadius = 3,
                },
            };
            // The inline background overrides Unity's own hover style, so hover is set here.
            button.RegisterCallback<PointerEnterEvent>(_ => button.style.backgroundColor = FuryColors.ButtonHover);
            button.RegisterCallback<PointerLeaveEvent>(_ => button.style.backgroundColor = resting);
            return button;
        }

        /**
         * Makes an element act as a button: click, Space or Return activates it, the pointer hovers it,
         * and keyboard focus shows an orange outline.
         */
        internal static void Clickable(VisualElement element, Action onClick, Color? hover = null) {
            element.focusable = true;
            element.RegisterCallback<ClickEvent>(_ => onClick());
            element.RegisterCallback<KeyDownEvent>(e => {
                if (e.keyCode != KeyCode.Space && e.keyCode != KeyCode.Return && e.keyCode != KeyCode.KeypadEnter) return;
                e.StopPropagation();
                onClick();
            });
            if (hover.HasValue) {
                var resting = element.style.backgroundColor;
                element.RegisterCallback<PointerEnterEvent>(_ => element.style.backgroundColor = hover.Value);
                element.RegisterCallback<PointerLeaveEvent>(_ => element.style.backgroundColor = resting);
            }
            element.RegisterCallback<FocusInEvent>(_ => Outline(element, FuryColors.Orange));
            element.RegisterCallback<FocusOutEvent>(_ => Outline(element, Color.clear));
        }

        private static void Outline(VisualElement element, Color color) {
            element.style.borderTopColor = element.style.borderBottomColor =
                element.style.borderLeftColor = element.style.borderRightColor = color;
            var width = color.a > 0 ? 1f : 0f;
            element.style.borderTopWidth = element.style.borderBottomWidth =
                element.style.borderLeftWidth = element.style.borderRightWidth = width;
        }

        /** A thin track with a fill at `fraction` of its width; null fractions draw nothing. */
        internal static VisualElement Bar(float height, params (float? Fraction, Color Color)[] fills) {
            var track = new VisualElement { style = { height = height, backgroundColor = FuryColors.Well, flexGrow = 1 } };
            foreach (var (fraction, color) in fills) {
                if (!fraction.HasValue || fraction.Value <= 0) continue;
                track.Add(new VisualElement {
                    style = {
                        position = Position.Absolute, left = 0, top = 0, bottom = 0,
                        width = Length.Percent(Mathf.Clamp01(fraction.Value) * 100f),
                        minWidth = 2,
                        backgroundColor = color,
                    },
                });
            }
            return track;
        }

        internal static void Pad(VisualElement element, float vertical, float horizontal) {
            element.style.paddingTop = element.style.paddingBottom = vertical;
            element.style.paddingLeft = element.style.paddingRight = horizontal;
        }

        internal static void Border(VisualElement element, Color color, bool top = true, bool bottom = true,
            bool sides = true, float radius = 0) {
            if (top) {
                element.style.borderTopWidth = 1;
                element.style.borderTopColor = color;
            }
            if (bottom) {
                element.style.borderBottomWidth = 1;
                element.style.borderBottomColor = color;
            }
            if (sides) {
                element.style.borderLeftWidth = element.style.borderRightWidth = 1;
                element.style.borderLeftColor = element.style.borderRightColor = color;
            }
            if (radius > 0) {
                element.style.borderTopLeftRadius = element.style.borderTopRightRadius =
                    element.style.borderBottomLeftRadius = element.style.borderBottomRightRadius = radius;
            }
        }
    }
}
