// Builds world-space panels at runtime (legacy UI text: no extra font assets). Each canvas gets a
// TrackedDeviceGraphicRaycaster so controller rays and finger pokes (XRI UI interaction) press buttons.
using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Tether.UI
{
    public static class UIKit
    {
        public static readonly Color Ink = new(0.96f, 0.95f, 0.92f);
        public static readonly Color Card = new(0.06f, 0.06f, 0.07f, 0.94f);
        public static readonly Color ButtonBg = new(0.96f, 0.95f, 0.92f);
        public static readonly Color ButtonInk = new(0.06f, 0.06f, 0.07f);
        public const float PixelsPerMetre = 1000f;

        static Font _font;
        public static Font Font => _font ? _font : _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        public static Canvas Canvas(string name, Transform parent, Vector2 sizePx, Vector3 localPos)
        {
            var go = new GameObject(name, typeof(Canvas), typeof(CanvasScaler), typeof(TrackedDeviceGraphicRaycaster));
            go.transform.SetParent(parent, false);
            var c = go.GetComponent<Canvas>();
            c.renderMode = RenderMode.WorldSpace;
            c.worldCamera = UnityEngine.Camera.main;
            var rt = (RectTransform)go.transform;
            rt.sizeDelta = sizePx;
            rt.localPosition = localPos;
            rt.localScale = Vector3.one / PixelsPerMetre;
            var bg = Image(go.transform, "Background", Card);
            Stretch(bg.rectTransform, 0);
            var outline = bg.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(1, 1, 1, 0.5f);
            outline.effectDistance = new Vector2(2, -2);
            return c;
        }

        public static Image Image(Transform parent, string name, Color color)
        {
            var img = new GameObject(name, typeof(Image)).GetComponent<Image>();
            img.transform.SetParent(parent, false);
            img.color = color;
            return img;
        }

        public static Text Text(Transform parent, string name, int size, TextAnchor anchor, FontStyle style = FontStyle.Normal)
        {
            var t = new GameObject(name, typeof(Text)).GetComponent<Text>();
            t.transform.SetParent(parent, false);
            t.font = Font;
            t.fontSize = size;
            t.fontStyle = style;
            t.color = Ink;
            t.alignment = anchor;
            t.lineSpacing = 1.15f;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            return t;
        }

        public static Button Button(Transform parent, string name, string label, int fontSize, UnityAction onClick)
        {
            var img = Image(parent, name, ButtonBg);
            var b = img.gameObject.AddComponent<Button>();
            var colors = b.colors;
            colors.highlightedColor = new Color(0.8f, 0.8f, 0.78f);
            colors.pressedColor = new Color(0.55f, 0.55f, 0.53f);
            colors.disabledColor = new Color(0.35f, 0.35f, 0.35f, 0.6f);
            b.colors = colors;
            var t = Text(img.transform, "Label", fontSize, TextAnchor.MiddleCenter, FontStyle.Bold);
            t.color = ButtonInk;
            t.text = label;
            Stretch(t.rectTransform, 6);
            if (onClick != null) b.onClick.AddListener(onClick);
            return b;
        }

        public static void SetLabel(Button b, string label) => b.GetComponentInChildren<Text>().text = label;

        public static void Stretch(RectTransform r, float pad)
        {
            r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
            r.offsetMin = new Vector2(pad, pad); r.offsetMax = new Vector2(-pad, -pad);
        }

        /// <summary>Place a rect by pixel offsets from the parent's top-left corner.</summary>
        public static void Place(RectTransform r, float x, float y, float w, float h)
        {
            r.anchorMin = r.anchorMax = new Vector2(0, 1);
            r.pivot = new Vector2(0, 1);
            r.anchoredPosition = new Vector2(x, -y);
            r.sizeDelta = new Vector2(w, h);
        }

        /// <summary>Turns a panel to face a point (the participant's head), upright.</summary>
        public static void Face(Transform panel, Vector3 viewer)
        {
            var d = panel.position - viewer;
            d.y = 0;
            if (d.sqrMagnitude > 1e-4f) panel.rotation = Quaternion.LookRotation(d.normalized, Vector3.up);
        }
    }
}
