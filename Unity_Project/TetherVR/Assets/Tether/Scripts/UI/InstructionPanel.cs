// The participant's instruction panel: one block of text, an optional main button, a "Hear again"
// button that replays the spoken instruction, and a footer line (countdowns, paused).
using System;
using Tether.Flow;
using UnityEngine;
using UnityEngine.UI;

namespace Tether.UI
{
    public class InstructionPanel : MonoBehaviour
    {
        public Vector2 sizePx = new(1100, 640);

        Canvas _canvas;
        Text _title, _body, _footer;
        Button _main, _replay;
        Action _onMain;
        string _spoken;

        public bool Visible => _canvas && _canvas.gameObject.activeSelf;
        public bool MainInteractable => _main && _main.gameObject.activeSelf && _main.interactable;

        void Awake() => Build();

        void Build()
        {
            if (_canvas) return;
            _canvas = UIKit.Canvas("Instruction Canvas", transform, sizePx, Vector3.zero);
            var t = _canvas.transform;
            _title = UIKit.Text(t, "Title", 30, TextAnchor.UpperLeft, FontStyle.Bold);
            UIKit.Place(_title.rectTransform, 56, 40, sizePx.x - 112, 44);
            _body = UIKit.Text(t, "Body", 40, TextAnchor.UpperLeft);
            UIKit.Place(_body.rectTransform, 56, 100, sizePx.x - 112, sizePx.y - 260);
            _footer = UIKit.Text(t, "Footer", 28, TextAnchor.MiddleLeft, FontStyle.Italic);
            UIKit.Place(_footer.rectTransform, 56, sizePx.y - 130, sizePx.x - 560, 90);
            _replay = UIKit.Button(t, "Replay", Strings.Get("btn_replay"), 30, () => Speech.Say(_spoken));
            UIKit.Place((RectTransform)_replay.transform, sizePx.x - 500, sizePx.y - 130, 190, 90);
            _main = UIKit.Button(t, "Main", "", 36, () => _onMain?.Invoke());
            UIKit.Place((RectTransform)_main.transform, sizePx.x - 290, sizePx.y - 130, 234, 90);
        }

        /// <summary>Show text (spoken aloud). <paramref name="button"/> null hides the main button.</summary>
        public void Show(string title, string body, string button, Action onMain, bool speak = true)
        {
            Build();
            _canvas.gameObject.SetActive(true);
            _title.text = title ?? "";
            _body.text = body ?? "";
            _footer.text = "";
            _spoken = body;
            _onMain = onMain;
            _main.gameObject.SetActive(button != null);
            _main.interactable = true;
            if (button != null) UIKit.SetLabel(_main, button);
            _replay.gameObject.SetActive(!string.IsNullOrEmpty(body));
            if (speak) Speech.Say(body);
        }

        public void SetFooter(string text) { if (_footer) _footer.text = text ?? ""; }
        public void SetMainInteractable(bool on) { if (_main) _main.interactable = on; }
        public void PressMain() { if (MainInteractable) _onMain?.Invoke(); } // tests / keyboard
        public void Hide() { if (_canvas) _canvas.gameObject.SetActive(false); }
    }
}
