// Shown before a session starts: a short "please wait" card with a soft pulsing dot. The pairing
// code sits small in the corner once linked (it must match the laptop dashboard).
using Tether.Flow;
using Tether.Net;
using UnityEngine;
using UnityEngine.UI;

namespace Tether.UI
{
    public class WaitingRoomPanel : MonoBehaviour
    {
        public MonitorLink link;
        public Vector2 sizePx = new(820, 300);

        Canvas _canvas;
        Text _body, _code;
        Image _dot;

        public bool Visible => _canvas && _canvas.gameObject.activeSelf;

        void Awake()
        {
            if (!link) link = FindFirstObjectByType<MonitorLink>();
            _canvas = UIKit.Canvas("Waiting Canvas", transform, sizePx, Vector3.zero);
            var t = _canvas.transform;
            _dot = UIKit.Image(t, "Dot", UIKit.Accent);
            _dot.sprite = UIKit.Rounded;
            UIKit.Place(_dot.rectTransform, 64, sizePx.y / 2 - 14, 28, 28);
            _body = UIKit.Text(t, "Body", 40, TextAnchor.MiddleLeft);
            UIKit.Place(_body.rectTransform, 120, 40, sizePx.x - 184, sizePx.y - 80);
            _code = UIKit.Text(t, "Code", 24, TextAnchor.LowerRight, FontStyle.Bold);
            _code.color = UIKit.Muted;
            UIKit.Place(_code.rectTransform, sizePx.x - 264, sizePx.y - 64, 220, 40);
        }

        public void Show() { _canvas.gameObject.SetActive(true); }
        public void Hide() { _canvas.gameObject.SetActive(false); }

        void Update()
        {
            if (!Visible) return;
            _body.text = Strings.Get("waiting");
            bool linked = link && link.State == LinkState.Connected;
            _code.text = linked ? link.PairCode : "";
            float a = linked ? 1f : 0.35f + 0.65f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 3f));
            _dot.color = new Color(UIKit.Accent.r, UIKit.Accent.g, UIKit.Accent.b, a);
        }
    }
}
