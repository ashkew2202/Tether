// Builds world-space panels at runtime (legacy UI text: no extra font assets). Each canvas gets a
// TrackedDeviceGraphicRaycaster so controller rays and finger pokes (XRI UI interaction) press buttons.
// Look: rounded frosted cards with a soft shadow, pill buttons that grow on hover and squash on press;
// the rounded shape is a 9-sliced sprite drawn in code, so no image assets are needed.
using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Tether.UI
{
    public enum ButtonStyle { Primary, Ghost, Round }

    public static class UIKit
    {
        public static readonly Color Ink = new(0.97f, 0.96f, 0.94f);
        public static readonly Color Muted = new(0.97f, 0.96f, 0.94f, 0.55f);
        public static readonly Color Accent = new(1f, 0.8f, 0.42f);           // warm amber, like the markers
        public static readonly Color Card = new(0.09f, 0.1f, 0.12f, 0.86f);
        public static readonly Color ButtonInk = new(0.08f, 0.08f, 0.09f);
        public static readonly Color GhostBg = new(1f, 1f, 1f, 0.12f);
        public const float PixelsPerMetre = 1000f;

        static Font _font;
        public static Font Font => _font ? _font : _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        static Sprite _round;
        /// <summary>White rounded square, 9-sliced: corners stay round at any size.</summary>
        public static Sprite Rounded
        {
            get
            {
                if (_round) return _round;
                const int n = 128, r = 60;
                var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                var px = new Color32[n * n];
                for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float cx = Mathf.Clamp(x + 0.5f, r, n - r), cy = Mathf.Clamp(y + 0.5f, r, n - r);
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(cx, cy));
                    byte a = (byte)(255 * Mathf.Clamp01(r - d + 0.5f));   // 1-pixel anti-aliased edge
                    px[y * n + x] = new Color32(255, 255, 255, a);
                }
                tex.SetPixels32(px);
                tex.Apply(false, true);
                _round = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100, 0,
                    SpriteMeshType.FullRect, new Vector4(r, r, r, r));
                return _round;
            }
        }

        static Image RoundImage(Transform parent, string name, Color color, float cornerPx)
        {
            var img = Image(parent, name, color);
            img.sprite = Rounded;
            img.type = UnityEngine.UI.Image.Type.Sliced;
            img.pixelsPerUnitMultiplier = 60f / Mathf.Max(1f, cornerPx); // sprite corner is 60 px
            return img;
        }

        public static Canvas Canvas(string name, Transform parent, Vector2 sizePx, Vector3 localPos)
        {
            var go = new GameObject(name, typeof(Canvas), typeof(CanvasScaler), typeof(TrackedDeviceGraphicRaycaster), typeof(CanvasGroup));
            go.transform.SetParent(parent, false);
            var c = go.GetComponent<Canvas>();
            c.renderMode = RenderMode.WorldSpace;
            c.worldCamera = UnityEngine.Camera.main;
            var rt = (RectTransform)go.transform;
            rt.sizeDelta = sizePx;
            rt.localPosition = localPos;
            rt.localScale = Vector3.one / PixelsPerMetre;
            var shadow = RoundImage(go.transform, "Shadow", new Color(0, 0, 0, 0.28f), 56);
            Stretch(shadow.rectTransform, -10);
            shadow.rectTransform.anchoredPosition = new Vector2(0, -10);
            shadow.raycastTarget = false;
            var bg = RoundImage(go.transform, "Background", Card, 48);
            Stretch(bg.rectTransform, 0);
            go.AddComponent<PanelFx>();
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
            t.lineSpacing = 1.2f;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            return t;
        }

        public static Button Button(Transform parent, string name, string label, int fontSize, UnityAction onClick,
                                    ButtonStyle style = ButtonStyle.Primary)
        {
            var img = RoundImage(parent, name, style == ButtonStyle.Ghost ? GhostBg : style == ButtonStyle.Round ? GhostBg : Accent,
                style == ButtonStyle.Round ? 60 : 40);
            var b = img.gameObject.AddComponent<Button>();
            b.transition = Selectable.Transition.None; // ButtonFx animates instead
            var t = Text(img.transform, "Label", fontSize, TextAnchor.MiddleCenter, FontStyle.Bold);
            t.color = style == ButtonStyle.Primary ? ButtonInk : Ink;
            t.text = label;
            Stretch(t.rectTransform, 6);
            var fx = img.gameObject.AddComponent<ButtonFx>();
            fx.Init(b, img, t, style);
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
            r.pivot = new Vector2(0.5f, 0.5f);               // centre pivot: buttons scale around their middle
            r.anchoredPosition = new Vector2(x + w / 2, -(y + h / 2));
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
