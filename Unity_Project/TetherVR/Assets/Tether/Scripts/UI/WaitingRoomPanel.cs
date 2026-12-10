// Shown before a session starts: asks the participant to wait, and shows the researcher the pairing
// code and the monitor connection (the code must match the one on the laptop dashboard).
using Tether.Flow;
using Tether.Net;
using UnityEngine;
using UnityEngine.UI;

namespace Tether.UI
{
    public class WaitingRoomPanel : MonoBehaviour
    {
        public MonitorLink link;
        public Vector2 sizePx = new(900, 420);

        Canvas _canvas;
        Text _body, _code, _status;

        public bool Visible => _canvas && _canvas.gameObject.activeSelf;

        void Awake()
        {
            if (!link) link = FindFirstObjectByType<MonitorLink>();
            _canvas = UIKit.Canvas("Waiting Canvas", transform, sizePx, Vector3.zero);
            var t = _canvas.transform;
            _body = UIKit.Text(t, "Body", 40, TextAnchor.UpperLeft);
            UIKit.Place(_body.rectTransform, 56, 48, sizePx.x - 112, 120);
            _code = UIKit.Text(t, "Code", 96, TextAnchor.MiddleLeft, FontStyle.Bold);
            UIKit.Place(_code.rectTransform, 56, 180, sizePx.x - 112, 120);
            _status = UIKit.Text(t, "Status", 26, TextAnchor.UpperLeft, FontStyle.Italic);
            UIKit.Place(_status.rectTransform, 56, 320, sizePx.x - 112, 70);
        }

        public void Show() { _canvas.gameObject.SetActive(true); }
        public void Hide() { _canvas.gameObject.SetActive(false); }

        void Update()
        {
            if (!Visible) return;
            _body.text = Strings.Get("waiting");
            if (!link) { _code.text = ""; _status.text = "No monitor link in this build."; return; }
            _code.text = link.State == LinkState.Connected ? link.PairCode : "----";
            _status.text = link.State switch
            {
                LinkState.Connected => $"Connected to the monitor. Code {link.PairCode} must match the laptop.",
                LinkState.Connecting => "Connecting to the monitor...",
                LinkState.Rejected => "The monitor refused: " + link.LastError,
                _ => "Looking for the monitor on this Wi-Fi...",
            };
        }
    }
}
