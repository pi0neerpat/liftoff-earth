using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>Allocation-free drawing helpers for the Viewer Home and Flight controls.</summary>
    internal static class UiControls
    {
        private static readonly GUIContent Content = new GUIContent();
        private static GUIStyle ToggleLabel, ToggleNote, Inset, SegmentRailStyle, KbdStyle, KbdText;
        private static GUIStyle ToggleOn, ToggleOnHover, ToggleOff, ToggleHover, IconStyle, DangerIconStyle;
        private static GUIStyle SliderTrack, SliderFill;
        private static GUIStyle SegmentStyle, SegmentSelected, SegmentSmall, SegmentSmallSelected;

        private static readonly string[] NotchIds =
            { "pause.env.graphics.off", "pause.env.graphics.low", "pause.env.graphics.medium", "pause.env.graphics.high" };
        private static readonly GUIContent[] Notches =
            { new GUIContent("Off"), new GUIContent("Low"), new GUIContent("Medium"), new GUIContent("High") };

        internal static void Initialize()
        {
            ToggleLabel = Label(HomeSkin.Text, 14, FontStyle.Bold);
            ToggleNote = Label(HomeSkin.SecondaryText, 12, FontStyle.Normal);
            KbdText = new GUIStyle(HomeSkin.HotkeyText) { alignment = TextAnchor.MiddleCenter };
            KbdText.normal.textColor = new Color(0.78f, 0.81f, 0.84f, 1f);
            ToggleOn = Box(HomeSkin.Good, HomeSkin.Signal, 1f, 11);
            ToggleOnHover = Box(HomeSkin.Good, Color.white, 1.5f, 11);
            ToggleOff = Box(new Color(0.11f, 0.15f, 0.22f, 1f), new Color(1f, 1f, 1f, 0.18f), 1f, 11);
            ToggleHover = Box(new Color(0.11f, 0.15f, 0.22f, 1f), HomeSkin.Signal, 1f, 11);
            SliderTrack = Box(new Color(0.015f, 0.025f, 0.045f, 1f), Color.clear, 0f, 3);
            SliderFill = Box(HomeSkin.Signal, Color.clear, 0f, 3);
            IconStyle = Button(HomeSkin.Text, new Color(1f, 1f, 1f, 0.025f), new Color(1f, 1f, 1f, 0.09f), new Color(1f, 1f, 1f, 0.12f));
            DangerIconStyle = Button(HomeSkin.Danger, new Color(1f, 1f, 1f, 0.025f), new Color(HomeSkin.Danger.r, HomeSkin.Danger.g, HomeSkin.Danger.b, 0.18f), new Color(HomeSkin.Danger.r, HomeSkin.Danger.g, HomeSkin.Danger.b, 0.25f));
            Inset = Box(new Color(0.015f, 0.025f, 0.045f, 0.44f), new Color(1f, 1f, 1f, 0.06f), 1f, 8);
            SegmentRailStyle = Box(new Color(0.01f, 0.02f, 0.04f, 0.86f), new Color(1f, 1f, 1f, 0.16f), 1f, 9);
            KbdStyle = Box(new Color(0f, 0f, 0f, 0.34f), new Color(1f, 1f, 1f, 0.22f), 1f, 4);
            SegmentStyle = Button(HomeSkin.Text, new Color(1f, 1f, 1f, 0.02f), Color.clear, Color.clear);
            SegmentSelected = Button(HomeSkin.Text, new Color(HomeSkin.Signal.r, HomeSkin.Signal.g, HomeSkin.Signal.b, 0.22f), HomeSkin.Signal, HomeSkin.Signal);
            SegmentStyle.fontSize = SegmentSelected.fontSize = 11;
            SegmentStyle.padding = SegmentSelected.padding = new RectOffset(3, 3, 2, 2);
            SegmentSmall = new GUIStyle(SegmentStyle) { fontSize = 9 };
            SegmentSmallSelected = new GUIStyle(SegmentSelected) { fontSize = 9 };
        }

        internal static bool ToggleRow(Rect rect, string label, bool value) => ToggleRow(rect, label, null, value);

        internal static bool ToggleRow(Rect rect, string label, string sublabel, bool value, string tourId = null)
        {
            if (tourId != null) UiTourRunner.RecordControl(tourId, rect);
            if (GUI.Button(rect, GUIContent.none, HomeSkin.Glass)) value = !value;
            if (Event.current.type != EventType.Repaint) return value;
            bool hovered = rect.Contains(Event.current.mousePosition);
            float switchW = 40f, switchH = 22f;
            Rect sw = new Rect(rect.xMax - switchW - 12f, rect.center.y - switchH * 0.5f, switchW, switchH);
            GUIStyle switchStyle = value ? (hovered ? ToggleOnHover : ToggleOn) : (hovered ? ToggleHover : ToggleOff);
            HomeSkin.Fill(sw, switchStyle.normal.background, GUI.enabled ? Color.white : new Color(1f, 1f, 1f, 0.45f));
            Rect thumb = new Rect(value ? sw.xMax - 19f : sw.x + 3f, sw.y + 3f, 16f, 16f);
            Color oldColor = GUI.color;
            GUI.color = GUI.enabled ? oldColor : new Color(oldColor.r, oldColor.g, oldColor.b, oldColor.a * 0.45f);
            GUI.DrawTexture(thumb, HomeSkin.Circle);
            GUI.color = oldColor;
            float textY = sublabel == null ? rect.y : rect.center.y - 19f;
            Rect text = new Rect(rect.x + 12f, textY, sw.x - rect.x - 20f, sublabel == null ? rect.height : 20f);
            Content.text = label;
            GUI.Label(text, Content, rect.width < 220f ? ToggleNote : ToggleLabel);
            if (sublabel != null)
            {
                Content.text = sublabel;
                GUI.Label(new Rect(text.x, text.yMax, text.width, 18f), Content, ToggleNote);
            }
            return value;
        }

        internal static int Segmented(Rect rect, string[] options, int selected, string idPrefix = null) =>
            Segmented(rect, options, selected, idPrefix, null, out _);

        internal static int Segmented(Rect rect, string[] options, int selected, string idPrefix, string[] ids, out bool clicked)
        {
            clicked = false;
            if (options == null || options.Length == 0) return selected;
            GUI.Box(rect, GUIContent.none, SegmentRailStyle);
            float segmentWidth = rect.width / options.Length;
            bool small = false;
            for (int i = 0; i < options.Length && !small; i++)
            {
                Content.text = options[i];
                small = SegmentStyle.CalcSize(Content).x > segmentWidth;
            }

            float x = rect.x;
            for (int i = 0; i < options.Length; i++)
            {
                float end = i + 1 == options.Length ? rect.xMax
                    : rect.x + segmentWidth * (i + 1);
                var item = new Rect(x, rect.y, end - x, rect.height);
                Content.text = options[i];
                GUIStyle style = small ? (i == selected ? SegmentSmallSelected : SegmentSmall)
                    : (i == selected ? SegmentSelected : SegmentStyle);
                if (ids != null) UiTourRunner.RecordControl(ids[i], item);
                else if (idPrefix != null) UiTourRunner.RecordSegment(idPrefix, i, item);
                if (GUI.Button(item, Content, style))
                {
                    clicked = true;
                    selected = i;
                }
                if (i > 0 && Event.current.type == EventType.Repaint)
                {
                    Color oldColor = GUI.color;
                    GUI.color = new Color(1f, 1f, 1f, 0.15f);
                    GUI.DrawTexture(new Rect(item.x, rect.y + 6f, 1f, rect.height - 12f), Texture2D.whiteTexture);
                    GUI.color = oldColor;
                }
                x = end;
            }
            return selected;
        }

        internal static bool TierButton(Rect rect, int index, bool selected) =>
            GUI.Button(rect, Notches[index], selected ? SegmentSelected : SegmentStyle);

        internal static int NotchedSlider(Rect rect, int selected)
        {
            float step = rect.width / 4f;
            var rail = new Rect(rect.x + step * 0.5f, rect.y, step * 3f, 24f);
            for (int i = 0; i < Notches.Length; i++)
            {
                var label = new Rect(rect.x + i * step, rail.yMax, step, rect.height - rail.height);
                UiTourRunner.RecordControl(NotchIds[i], label);
                if (Event.current.type != EventType.Repaint) continue;
                GUI.Label(label, Notches[i], KbdText);
                HomeSkin.Fill(new Rect(label.center.x - 1f, rail.center.y - 7f, 2f, 14f), HomeSkin.Pixel, HomeSkin.SecondaryText);
            }
            return Mathf.RoundToInt(DrawSlider(rail, rect, selected, 0f, 3f, "pause.env.graphics_quality"));
        }

        internal static float Slider(Rect rect, float value, float min, float max, string tourId = null)
            => DrawSlider(rect, rect, value, min, max, tourId);

        private static float DrawSlider(Rect rect, Rect hit, float value, float min, float max, string tourId)
        {
            Rect rail = new Rect(rect.x, rect.center.y - 3f, rect.width, 6f);
            float span = Mathf.Max(0.0001f, max - min);

            int id = GUIUtility.GetControlID(FocusType.Passive, rect);
            Event e = Event.current;
            if (tourId != null) UiTourRunner.RecordControl(tourId, rect);
            if (GUI.enabled && GUIUtility.hotControl == 0 && e.type == EventType.MouseDown && e.button == 0 && hit.Contains(e.mousePosition))
            {
                GUIUtility.hotControl = id;
                value = ValueAt(e.mousePosition.x, rect, min, max);
                e.Use();
            }
            else if (GUI.enabled && e.type == EventType.MouseDrag && GUIUtility.hotControl == id)
            {
                value = ValueAt(e.mousePosition.x, rect, min, max);
                e.Use();
            }
            else if (GUIUtility.hotControl == id && (e.type == EventType.Ignore || (e.type == EventType.MouseUp && e.button == 0)))
            {
                GUIUtility.hotControl = 0;
                e.Use();
            }
            if (e.type != EventType.Repaint) return Mathf.Clamp(value, min, max);
            float t = Mathf.Clamp01((value - min) / span);
            GUI.Box(rail, GUIContent.none, SliderTrack);
            var active = new Rect(rail.x, rail.y, rail.width * t, rail.height);
            if (active.width > 0f) GUI.Box(active, GUIContent.none, SliderFill);
            float cx = rail.x + rail.width * t;
            var thumb = new Rect(cx - 9f, rect.center.y - 9f, 18f, 18f);
            bool hot = GUIUtility.hotControl == id || hit.Contains(e.mousePosition);
            Color oldColor = GUI.color;
            GUI.color = GUI.enabled ? oldColor : new Color(oldColor.r, oldColor.g, oldColor.b, oldColor.a * 0.45f);
            GUI.DrawTexture(thumb, HomeSkin.Circle);
            if (hot && GUI.enabled)
            {
                GUI.color = HomeSkin.Signal;
                GUI.DrawTexture(new Rect(cx - 12f, rect.center.y - 12f, 24f, 24f), HomeSkin.Ring);
            }
            GUI.color = oldColor;
            return Mathf.Clamp(value, min, max);
        }

        private static float ValueAt(float x, Rect rect, float min, float max)
        {
            return Mathf.Lerp(min, max, Mathf.Clamp01((x - rect.x) / Mathf.Max(1f, rect.width)));
        }

        internal static bool Primary(Rect rect, string label) => Button(rect, label, HomeSkin.Primary);
        internal static bool Secondary(Rect rect, string label) => Button(rect, label, HomeSkin.Ghost);
        internal static bool Quit(Rect rect) => Button(rect, "Quit", HomeSkin.Quit);
        internal static bool FlyNow(Rect rect, bool primary)
        {
            bool clicked = Button(rect, "Fly now", primary ? HomeSkin.FlyPrimary : HomeSkin.FlySecondary);
            HomeSkin.Fill(new Rect(rect.xMax - 23f, rect.center.y - 8f, 16f, 16f),
                HomeSkin.Chevron, primary ? HomeSkin.Ink : HomeSkin.Signal);
            return clicked;
        }

        internal static bool Danger(Rect rect, string label) => Button(rect, label, HomeSkin.DangerButton);

        internal static bool IconButton(Rect rect, Texture2D icon) => IconButton(rect, icon, HomeSkin.Text);
        internal static bool IconButton(Rect rect, Texture2D icon, Color tint) => IconButtonCore(rect, icon, tint, false);
        internal static bool DangerIconButton(Rect rect, Texture2D icon) => IconButtonCore(rect, icon, HomeSkin.Danger, true);

        private static bool IconButtonCore(Rect rect, Texture2D icon, Color tint, bool danger)
        {
            bool hovered = rect.Contains(Event.current.mousePosition);
            GUIStyle iconButton = danger ? DangerIconStyle : IconStyle;
            if (GUI.Button(rect, GUIContent.none, iconButton))
            {
                return true;
            }
            if (Event.current.type == EventType.Repaint && icon != null)
            {
                var old = GUI.color;
                GUI.color = GUI.enabled ? (hovered ? (danger ? HomeSkin.Danger : HomeSkin.Signal) : tint) : new Color(tint.r, tint.g, tint.b, tint.a * 0.4f);
                float size = Mathf.Min(rect.width, rect.height) * 0.48f;
                GUI.DrawTexture(new Rect(rect.center.x - size / 2f, rect.center.y - size / 2f, size, size), icon);
                GUI.color = old;
            }
            return false;
        }

        internal static void SectionCard(Rect rect) { GUI.Box(rect, GUIContent.none, HomeSkin.Card); }
        internal static void InsetCard(Rect rect)
        {
            GUI.Box(rect, GUIContent.none, Inset);
        }

        internal static void Kbd(Rect rect, string label)
        {
            GUI.Box(rect, GUIContent.none, KbdStyle);
            Content.text = label;
            GUI.Label(rect, Content, KbdText);
        }

        private static bool Button(Rect rect, string label, GUIStyle style)
        {
            Content.text = label;
            return GUI.Button(rect, Content, style);
        }

        private static GUIStyle Label(Color color, int size, FontStyle weight)
        {
            var style = new GUIStyle { font = HomeSkin.Body.font, fontSize = size, fontStyle = weight, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, richText = false };
            style.normal.textColor = color;
            return style;
        }

        private static GUIStyle Button(Color color, Color normal, Color hover, Color active)
        {
            var style = Label(color, 13, FontStyle.Bold);
            style.alignment = TextAnchor.MiddleCenter;
            style.padding = new RectOffset(10, 10, 3, 3);
            style.border = new RectOffset(9, 9, 9, 9);
            style.normal.background = HomeSkin.Round(7, normal, new Color(1f, 1f, 1f, 0.10f), 1f);
            style.hover.background = HomeSkin.Round(7, hover, Color.clear, 0f);
            style.active.background = HomeSkin.Round(7, active, Color.clear, 0f);
            style.hover.textColor = style.active.textColor = color;
            return style;
        }

        private static GUIStyle Box(Color fill, Color line, float lineWidth, int radius)
        {
            var style = new GUIStyle { border = new RectOffset(radius + 2, radius + 2, radius + 2, radius + 2) };
            style.normal.background = HomeSkin.Round(radius, fill, line, lineWidth);
            return style;
        }

    }
}
