using System;
using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>
    /// Home screen look: "orbital night" glass panels over the globe, a signal-cyan line colour for selection and focus,
    /// and arming-amber for the one primary action (Fly now). Every texture and style is built once, on the first OnGUI
    /// that needs it, and kept for the life of the app: nothing here allocates per frame.
    /// </summary>
    internal static class HomeSkin
    {
        internal static readonly Color Ink = new Color(0.024f, 0.039f, 0.071f, 1f);
        internal static readonly Color Text = new Color(0.93f, 0.95f, 0.98f, 1f);
        internal static readonly Color Dim = new Color(0.62f, 0.68f, 0.77f, 1f);
        internal static readonly Color SecondaryText = new Color(0.68f, 0.71f, 0.74f, 1f);
        internal static readonly Color Faint = new Color(0.43f, 0.49f, 0.58f, 1f);
        internal static readonly Color Signal = new Color(0.42f, 0.86f, 1f, 1f);
        internal static readonly Color Arm = new Color(1f, 0.70f, 0.25f, 1f);
        internal static readonly Color Good = new Color(0.40f, 0.89f, 0.56f, 1f);
        internal static readonly Color Warn = new Color(1f, 0.74f, 0.32f, 1f);
        internal static readonly Color Danger = new Color(1f, 0.38f, 0.36f, 1f);

        /// <summary>Default skin with Home's button, text field, label and scrollbars: the map picker inherits it.</summary>
        internal static GUISkin Skin;
        internal static GUIStyle Title, Heading, Count, CardName, CardRegion, CardMeta, CardVisited, Mono, Body, Note, Hint, HotkeyText, CacheHeading, SettingsSummary, Attribution, AttributionLogo, Banner, BannerWarn,
            Glass, Card, ShortcutPanel, Primary, Ghost, FlyPrimary, FlySecondary, DangerButton, Segment, Expander;
        internal static GUIStyle[] Badge;   // 0 muted, 1 good, 2 warn, 3 plain
        internal static GUIStyle ThumbnailPlaceholder, Quit;
        internal static Texture2D Dot, Ring, Circle, Scrim, Pixel;
        internal static Texture2D Trash, StarFilled, StarOutline, Close, Chevron, Plus, Folder, CaretUp, CaretDown;

        internal static void Ensure()
        {
            if (Skin != null) return;
            Font display = OsFont("Bahnschrift", "Avenir Next Condensed", "Avenir Next", "Segoe UI", "Helvetica Neue");
            Font mono = OsFont("Menlo", "Consolas", "SF Mono", "DejaVu Sans Mono", "Courier New");

            Pixel = Texture2D.whiteTexture;
            Trash = Icon(0); StarFilled = Icon(1); StarOutline = Icon(2); Close = Icon(3);
            Chevron = Icon(4); Plus = Icon(5); Folder = Icon(6);
            CaretUp = Icon(7); CaretDown = Icon(8);
            Dot = Round(5, Color.white, Color.white, 0f);
            Circle = CircleTexture();
            Ring = Round(11, Color.clear, Color.white, 1.5f);
            Scrim = new Texture2D(64, 1, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            for (int x = 0; x < 64; x++) { float t = x / 63f; Scrim.SetPixel(x, 0, new Color(Ink.r, Ink.g, Ink.b, 0.78f * (1f - t * t))); }
            Scrim.Apply(false, true);

            var line = new Color(Signal.r, Signal.g, Signal.b, 0.16f);
            Glass = Box(Round(10, new Color(0.035f, 0.055f, 0.10f, 0.80f), line, 1f, new Color(0.02f, 0.03f, 0.06f, 0.86f)), 10);
            Card = Box(Round(10, new Color(0.05f, 0.075f, 0.13f, 0.82f), new Color(1f, 1f, 1f, 0.07f), 1f, new Color(0.03f, 0.045f, 0.085f, 0.86f)), 10);
            ShortcutPanel = Box(Round(8, new Color(0.04f, 0.05f, 0.07f, 0.74f), new Color(1f, 1f, 1f, 0.08f), 1f), 8);
            Card.hover.background = Round(10, new Color(0.07f, 0.10f, 0.17f, 0.88f), new Color(Signal.r, Signal.g, Signal.b, 0.30f), 1f, new Color(0.045f, 0.065f, 0.11f, 0.90f));
            Card.onNormal.background = Card.onHover.background = Round(10, new Color(0.07f, 0.15f, 0.24f, 0.92f), Signal, 1.5f, new Color(0.04f, 0.09f, 0.15f, 0.92f));

            Primary = Button(display, 15, FontStyle.Bold, Ink, Round(8, Arm, Color.clear, 0f), Round(8, new Color(1f, 0.79f, 0.42f, 1f), Color.clear, 0f), Round(8, new Color(0.88f, 0.58f, 0.16f, 1f), Color.clear, 0f), 8);
            Ghost = Button(display, 14, FontStyle.Bold, Text, Round(8, new Color(1f, 1f, 1f, 0.05f), new Color(1f, 1f, 1f, 0.16f), 1f),
                Round(8, new Color(Signal.r, Signal.g, Signal.b, 0.10f), new Color(Signal.r, Signal.g, Signal.b, 0.55f), 1f), Round(8, new Color(Signal.r, Signal.g, Signal.b, 0.20f), Signal, 1f), 8);
            Ghost.hover.textColor = Ghost.active.textColor = Signal;
            Quit = Button(display, 14, FontStyle.Bold, Text,
                Round(8, new Color(0.05f, 0.075f, 0.13f, 0.94f), new Color(1f, 1f, 1f, 0.28f), 1f),
                Round(8, new Color(0.16f, 0.08f, 0.11f, 0.96f), Danger, 1f),
                Round(8, new Color(0.25f, 0.10f, 0.13f, 0.96f), Danger, 1f), 8);
            FlyPrimary = new GUIStyle(Primary) { padding = new RectOffset(12, 32, 4, 4) };
            FlySecondary = new GUIStyle(Ghost) { padding = new RectOffset(12, 32, 4, 4) };
            DangerButton = Button(display, 14, FontStyle.Bold, Text, Round(8, new Color(Danger.r, Danger.g, Danger.b, 0.70f), Color.clear, 0f), Round(8, Danger, Color.clear, 0f), Round(8, new Color(0.8f, 0.25f, 0.24f, 1f), Color.clear, 0f), 8);
            Segment = new GUIStyle(Ghost) { fontSize = 13 };
            Segment.onNormal.background = Segment.onHover.background = Segment.onActive.background = Round(8, new Color(Signal.r, Signal.g, Signal.b, 0.22f), Signal, 1f);
            Segment.onNormal.textColor = Segment.onHover.textColor = Segment.onActive.textColor = Text;
            Expander = new GUIStyle(Ghost) { alignment = TextAnchor.MiddleLeft, padding = new RectOffset(14, 14, 0, 0) };

            Title = Label(display, 26, FontStyle.Bold, Text);
            Heading = Label(display, 17, FontStyle.Bold, Text);
            Count = Label(display, 13, FontStyle.Normal, Faint); Count.alignment = TextAnchor.MiddleRight;
            CardName = Label(display, 21, FontStyle.Bold, Text);
            CardRegion = Label(display, 14, FontStyle.Normal, Dim);
            CardMeta = Label(display, 11, FontStyle.Normal, Dim);
            CardVisited = Label(display, 10, FontStyle.Normal, Faint);
            Mono = Label(mono, 12, FontStyle.Normal, Faint);
            Body = Label(display, 15, FontStyle.Normal, Text);
            Note = Label(display, 13, FontStyle.Normal, SecondaryText); Note.wordWrap = true; Note.clipping = TextClipping.Clip;
            ThumbnailPlaceholder = new GUIStyle(Note) { alignment = TextAnchor.MiddleCenter };
            Hint = Label(mono, 12, FontStyle.Normal, SecondaryText);
            HotkeyText = Label(display, 11, FontStyle.Normal, SecondaryText);
            CacheHeading = Label(display, 12, FontStyle.Bold, SecondaryText);
            SettingsSummary = Label(display, 14, FontStyle.Bold, Text); SettingsSummary.alignment = TextAnchor.MiddleRight;
            Attribution = Label(display, 12, FontStyle.Normal, Text); Attribution.alignment = TextAnchor.LowerRight;
            AttributionLogo = Label(display, 16, FontStyle.Bold, Text);
            Banner = Label(display, 13, FontStyle.Normal, Text); Banner.wordWrap = true; Banner.padding = new RectOffset(14, 14, 6, 6);
            Banner.normal.background = Round(8, new Color(0.035f, 0.055f, 0.10f, 0.86f), line, 1f); Banner.border = new RectOffset(9, 9, 9, 9);
            BannerWarn = new GUIStyle(Banner);
            BannerWarn.normal.textColor = Warn;
            BannerWarn.normal.background = Round(8, new Color(0.16f, 0.10f, 0.03f, 0.90f), new Color(Warn.r, Warn.g, Warn.b, 0.55f), 1f);

            Badge = new GUIStyle[4];
            Color[] tint = { Dim, Good, Warn, Faint };
            for (int i = 0; i < 4; i++)
            {
                Badge[i] = Label(i == 3 ? mono : display, 12, i == 3 ? FontStyle.Normal : FontStyle.Bold, tint[i]);
                Badge[i].alignment = TextAnchor.MiddleCenter;
                Badge[i].padding = new RectOffset(i == 3 ? 2 : 9, i == 3 ? 2 : 9, 0, 0);
                if (i < 3) { Badge[i].normal.background = Round(5, new Color(tint[i].r, tint[i].g, tint[i].b, i == 0 ? 0.10f : 0.16f), new Color(tint[i].r, tint[i].g, tint[i].b, 0.30f), 1f); Badge[i].border = new RectOffset(6, 6, 6, 6); }
            }

            Skin = ScriptableObject.CreateInstance<GUISkin>();
            Skin.hideFlags = HideFlags.HideAndDontSave;
            if (display) Skin.font = display;
            Skin.label = Label(display, 14, FontStyle.Normal, Text);
            Skin.button = new GUIStyle(Ghost) { padding = new RectOffset(6, 6, 4, 4) };
            Skin.box = new GUIStyle(Glass);
            Skin.textField = Button(display, 15, FontStyle.Normal, Text, Round(7, new Color(0f, 0f, 0f, 0.45f), new Color(1f, 1f, 1f, 0.18f), 1f),
                Round(7, new Color(0f, 0f, 0f, 0.50f), new Color(1f, 1f, 1f, 0.30f), 1f), null, 7);
            Skin.textField.alignment = TextAnchor.MiddleLeft; Skin.textField.padding = new RectOffset(12, 12, 4, 4); Skin.textField.clipping = TextClipping.Clip;
            Skin.textField.focused.background = Skin.textField.onFocused.background = Round(7, new Color(0f, 0f, 0f, 0.55f), Signal, 1.5f);
            Skin.textField.focused.textColor = Text;
            Skin.settings.cursorColor = Signal;
            Skin.settings.selectionColor = new Color(Signal.r, Signal.g, Signal.b, 0.35f);
            Skin.scrollView = new GUIStyle();
            Skin.verticalScrollbar = new GUIStyle { fixedWidth = 6f, margin = new RectOffset(6, 0, 2, 2), border = new RectOffset(3, 3, 3, 3) };
            Skin.verticalScrollbar.normal.background = Round(3, new Color(1f, 1f, 1f, 0.05f), Color.clear, 0f);
            Skin.verticalScrollbarThumb = new GUIStyle { fixedWidth = 6f, border = new RectOffset(3, 3, 3, 3) };
            Skin.verticalScrollbarThumb.normal.background = Round(3, new Color(Signal.r, Signal.g, Signal.b, 0.45f), Color.clear, 0f);
            Skin.horizontalScrollbar = new GUIStyle { fixedHeight = 0f };
            UiControls.Initialize();
        }

        /// <summary>First installed family, else null (Unity's built-in font). Windows, macOS and Linux names are listed.</summary>
        private static Font OsFont(params string[] names)
        {
            string[] installed;
            try { installed = Font.GetOSInstalledFontNames(); } catch (Exception) { return null; }
            foreach (var n in names)
                if (Array.IndexOf(installed, n) >= 0) return Font.CreateDynamicFontFromOSFont(n, 16);
            return null;
        }

        /// <summary>Anti-aliased rounded rectangle for 9-slicing (border = radius + 2), top-to-bottom gradient fill, inner line.</summary>
        internal static Texture2D Round(int radius, Color fill, Color line, float lineWidth, Color? fillBottom = null)
        {
            int s = radius * 2 + 6;
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            var px = new Color[s * s];
            float half = s * 0.5f, inner = half - 1f - radius;   // one transparent pixel ring so bilinear edges stay soft
            Color bottom = fillBottom ?? fill;
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    Color sample = Color.clear;
                    for (int sy = 0; sy < 2; sy++)
                        for (int sx = 0; sx < 2; sx++)
                        {
                            float qx = Mathf.Abs(x + (sx == 0 ? 0.25f : 0.75f) - half) - inner;
                            float qy = Mathf.Abs(y + (sy == 0 ? 0.25f : 0.75f) - half) - inner;
                            float d = new Vector2(Mathf.Max(qx, 0f), Mathf.Max(qy, 0f)).magnitude + Mathf.Min(Mathf.Max(qx, qy), 0f) - radius;
                            Color c = Color.Lerp(bottom, fill, (y + (sy == 0 ? 0.25f : 0.75f)) / (s - 1f));
                            if (lineWidth > 0f) c = Color.Lerp(c, line, Mathf.Clamp01(d + lineWidth + 0.5f));
                            c.a *= Mathf.Clamp01(0.5f - d);
                            sample += c * 0.25f;
                        }
                    px[y * s + x] = sample;
                }
            tex.SetPixels(px);
            tex.Apply(false, true);
            return tex;
        }

        private static Texture2D CircleTexture()
        {
            const int size = 32;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float dx = x + 0.5f - size * 0.5f, dy = y + 0.5f - size * 0.5f;
                    float distance = Mathf.Sqrt(dx * dx + dy * dy) - (size * 0.5f - 1f);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(0.5f - distance));
                }
            texture.SetPixels(pixels);
            texture.Apply(false, true);
            return texture;
        }

        // Small cached line icons are drawn from signed-distance coverage, so they stay crisp at either UI scale.
        private static Texture2D Icon(int kind)
        {
            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float alpha = 0f;
                    for (int sy = 0; sy < 2; sy++)
                        for (int sx = 0; sx < 2; sx++)
                        {
                            float px = (x + (sx == 0 ? 0.25f : 0.75f)) / size * 2f - 1f;
                            float py = (y + (sy == 0 ? 0.25f : 0.75f)) / size * 2f - 1f;
                            alpha += Mathf.Clamp01(0.5f - IconDistance(kind, px, py) * 32f) * 0.25f;
                        }
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            texture.SetPixels(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private static float IconDistance(int kind, float x, float y)
        {
            switch (kind)
            {
                case 0:
                    float body = Polygon(x, y, -0.48f, 0.66f, 0.48f, 0.66f, 0.40f, -0.65f, -0.40f, -0.65f);
                    float lid = Stroke(x, y, -0.68f, 0.72f, 0.68f, 0.72f, 0.09f);
                    float handle = Stroke(x, y, -0.20f, 0.88f, 0.20f, 0.88f, 0.07f);
                    float ribs = Min3(Stroke(x, y, -0.20f, 0.50f, -0.16f, -0.48f, 0.025f),
                        Stroke(x, y, 0f, 0.50f, 0f, -0.48f, 0.025f),
                        Stroke(x, y, 0.20f, 0.50f, 0.16f, -0.48f, 0.025f));
                    return Mathf.Min(Mathf.Max(body, -ribs), Mathf.Min(lid, handle));
                case 1:
                case 2:
                    float star = StarPolygon(x, y);
                    return kind == 1 ? star : Mathf.Max(star, -StarPolygon(x / 0.72f, y / 0.72f) * 0.72f);
                case 3:
                    return Mathf.Min(Stroke(x, y, -0.52f, -0.52f, 0.52f, 0.52f, 0.075f),
                        Stroke(x, y, -0.52f, 0.52f, 0.52f, -0.52f, 0.075f));
                case 4:
                    return Mathf.Min(Stroke(x, y, -0.28f, 0.56f, 0.28f, 0f, 0.075f),
                        Stroke(x, y, 0.28f, 0f, -0.28f, -0.56f, 0.075f));
                case 5:
                    return Mathf.Min(Stroke(x, y, 0f, -0.58f, 0f, 0.58f, 0.075f),
                        Stroke(x, y, -0.58f, 0f, 0.58f, 0f, 0.075f));
                case 7:
                    return IconDistance(4, y, x);
                case 8:
                    return IconDistance(4, -y, x);
                default:
                    float folder = Polygon(x, y, -0.68f, -0.52f, 0.68f, -0.52f, 0.68f, 0.32f, -0.68f, 0.32f);
                    float tab = Polygon(x, y, -0.68f, 0.32f, -0.52f, 0.58f, 0.06f, 0.58f, 0.20f, 0.32f);
                    return Mathf.Min(folder, tab);
            }
        }

        private static float StarPolygon(float x, float y)
        {
            float distance = float.MaxValue;
            bool inside = false;
            float previousX = 0f, previousY = 0.72f;
            for (int i = 1; i <= 10; i++)
            {
                float angle = Mathf.PI * 0.5f - i * Mathf.PI / 5f;
                float r = i % 2 == 0 ? 0.72f : 0.31f;
                float nextX = Mathf.Cos(angle) * r, nextY = Mathf.Sin(angle) * r;
                distance = Mathf.Min(distance, SegmentDistance(x, y, previousX, previousY, nextX, nextY));
                if ((previousY > y) != (nextY > y) && x < (nextX - previousX) * (y - previousY) / (nextY - previousY) + previousX)
                    inside = !inside;
                previousX = nextX;
                previousY = nextY;
            }
            return inside ? -distance : distance;
        }

        private static float Polygon(float x, float y, float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3)
        {
            float d = Min3(SegmentDistance(x, y, x0, y0, x1, y1), SegmentDistance(x, y, x1, y1, x2, y2),
                SegmentDistance(x, y, x2, y2, x3, y3));
            float d4 = SegmentDistance(x, y, x3, y3, x0, y0);
            bool inside = (y0 > y) != (y1 > y) && x < (x1 - x0) * (y - y0) / (y1 - y0) + x0;
            inside ^= (y1 > y) != (y2 > y) && x < (x2 - x1) * (y - y1) / (y2 - y1) + x1;
            inside ^= (y2 > y) != (y3 > y) && x < (x3 - x2) * (y - y2) / (y3 - y2) + x2;
            inside ^= (y3 > y) != (y0 > y) && x < (x0 - x3) * (y - y3) / (y0 - y3) + x3;
            float distance = Mathf.Min(d, d4);
            return inside ? -distance : distance;
        }

        private static float Stroke(float x, float y, float x1, float y1, float x2, float y2, float radius)
        {
            return SegmentDistance(x, y, x1, y1, x2, y2) - radius;
        }

        private static float SegmentDistance(float x, float y, float x1, float y1, float x2, float y2)
        {
            float dx = x2 - x1, dy = y2 - y1;
            float t = Mathf.Clamp01(((x - x1) * dx + (y - y1) * dy) / Mathf.Max(0.0001f, dx * dx + dy * dy));
            float px = x1 + t * dx - x, py = y1 + t * dy - y;
            return Mathf.Sqrt(px * px + py * py);
        }

        private static float Min3(float a, float b, float c) => Mathf.Min(Mathf.Min(a, b), c);

        private static GUIStyle Box(Texture2D bg, int radius)
        {
            var s = new GUIStyle { border = new RectOffset(radius + 2, radius + 2, radius + 2, radius + 2) };
            s.normal.background = bg;
            return s;
        }

        private static GUIStyle Label(Font font, int size, FontStyle style, Color color)
        {
            var s = new GUIStyle { font = font, fontSize = size, fontStyle = style, alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip, richText = false };
            s.normal.textColor = color;
            return s;
        }

        private static GUIStyle Button(Font font, int size, FontStyle style, Color text, Texture2D normal, Texture2D hover, Texture2D active, int radius)
        {
            var s = Label(font, size, style, text);
            s.alignment = TextAnchor.MiddleCenter;
            s.border = new RectOffset(radius + 2, radius + 2, radius + 2, radius + 2);
            s.padding = new RectOffset(12, 12, 4, 4);
            s.normal.background = normal; s.hover.background = hover ?? normal; s.active.background = active ?? hover ?? normal;
            s.hover.textColor = s.active.textColor = text;
            return s;
        }

        /// <summary>Tinted fill, repaint only (callers draw from every OnGUI event).</summary>
        internal static void Fill(Rect r, Texture2D tex, Color c)
        {
            if (Event.current.type != EventType.Repaint) return;
            var old = GUI.color; GUI.color = c; GUI.DrawTexture(r, tex); GUI.color = old;
        }

        /// <summary>Viewfinder corner ticks: Home's selection and brand motif.</summary>
        internal static void Brackets(Rect r, Color c, float len = 12f, float t = 2f)
        {
            if (Event.current.type != EventType.Repaint) return;
            var old = GUI.color; GUI.color = c;
            GUI.DrawTexture(new Rect(r.x, r.y, len, t), Pixel); GUI.DrawTexture(new Rect(r.x, r.y, t, len), Pixel);
            GUI.DrawTexture(new Rect(r.xMax - len, r.y, len, t), Pixel); GUI.DrawTexture(new Rect(r.xMax - t, r.y, t, len), Pixel);
            GUI.DrawTexture(new Rect(r.x, r.yMax - t, len, t), Pixel); GUI.DrawTexture(new Rect(r.x, r.yMax - len, t, len), Pixel);
            GUI.DrawTexture(new Rect(r.xMax - len, r.yMax - t, len, t), Pixel); GUI.DrawTexture(new Rect(r.xMax - t, r.yMax - len, t, len), Pixel);
            GUI.color = old;
        }

        /// <summary>FPV crosshair mark beside the title: ring plus four ticks.</summary>
        internal static void Reticle(Rect r, Color c)
        {
            if (Event.current.type != EventType.Repaint) return;
            var old = GUI.color; GUI.color = c;
            GUI.DrawTexture(r, Ring);
            float cx = r.center.x, cy = r.center.y;
            GUI.DrawTexture(new Rect(cx - 1f, r.y - 4f, 2f, 7f), Pixel); GUI.DrawTexture(new Rect(cx - 1f, r.yMax - 3f, 2f, 7f), Pixel);
            GUI.DrawTexture(new Rect(r.x - 4f, cy - 1f, 7f, 2f), Pixel); GUI.DrawTexture(new Rect(r.xMax - 3f, cy - 1f, 7f, 2f), Pixel);
            GUI.DrawTexture(new Rect(cx - 1.5f, cy - 1.5f, 3f, 3f), Pixel);
            GUI.color = old;
        }
    }
}
