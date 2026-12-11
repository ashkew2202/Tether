// Button feel for the VR panels (see UIKit).
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Tether.UI
{
    /// <summary>Hover grows and brightens a button, press squashes it, release springs back.</summary>
    public class ButtonFx : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler
    {
        Button _b;
        Image _img;
        Text _label;
        Color _base, _hover;
        bool _over, _down;
        float _s = 1f;

        public void Init(Button b, Image img, Text label, ButtonStyle style)
        {
            _b = b; _img = img; _label = label;
            _base = img.color;
            _hover = style == ButtonStyle.Primary ? Color.Lerp(_base, Color.white, 0.35f) : new Color(1, 1, 1, 0.26f);
        }

        public void OnPointerEnter(PointerEventData e) => _over = true;
        public void OnPointerExit(PointerEventData e) { _over = false; _down = false; }
        public void OnPointerDown(PointerEventData e) => _down = true;
        public void OnPointerUp(PointerEventData e) => _down = false;
        void OnDisable() { _over = _down = false; _s = 1f; transform.localScale = Vector3.one; }

        void Update()
        {
            bool on = _b && _b.interactable;
            float target = !on ? 1f : _down ? 0.92f : _over ? 1.07f : 1f;
            _s = Mathf.Lerp(_s, target, 1f - Mathf.Exp(-18f * Time.unscaledDeltaTime));
            transform.localScale = Vector3.one * _s;
            var c = !on ? new Color(_base.r, _base.g, _base.b, _base.a * 0.35f) : _over ? _hover : _base;
            _img.color = Color.Lerp(_img.color, c, 1f - Mathf.Exp(-20f * Time.unscaledDeltaTime));
            if (_label) _label.color = new Color(_label.color.r, _label.color.g, _label.color.b, on ? 1f : 0.45f);
        }
    }
}
