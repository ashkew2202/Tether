// The participant's instruction card: a short heading, the instruction, an optional main button and
// a small "Again" button that replays the spoken instruction. A status pill (countdown, paused)
// appears only when there is something to say.
using System;
using Tether.Flow;
using UnityEngine;
using UnityEngine.UI;

namespace Tether.UI
{
    public class InstructionPanel : MonoBehaviour
    {
        public Vector2 sizePx = new(1040, 560);

        Canvas _canvas;
        PanelFx _fx;
        Text _title, _body, _footer;
        Image _footerPill;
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
            _fx = _canvas.GetComponent<PanelFx>();
            var t = _canvas.transform;
            _title = UIKit.Text(t, "Title", 30, TextAnchor.MiddleLeft, FontStyle.Bold);
            _title.color = UIKit.Accent;
            UIKit.Place(_title.rectTransform, 64, 44, sizePx.x - 128, 44);
            _body = UIKit.Text(t, "Body", 42, TextAnchor.UpperLeft);
            UIKit.Place(_body.rectTransform, 64, 104, sizePx.x - 128, sizePx.y - 240);

            _footerPill = UIKit.Image(t, "Status", UIKit.GhostBg);
            _footerPill.sprite = UIKit.Rounded;
            _footerPill.type = Image.Type.Sliced;
            _footerPill.pixelsPerUnitMultiplier = 60f / 36f;
            UIKit.Place(_footerPill.rectTransform, 64, sizePx.y - 118, 420, 72);
            _footer = UIKit.Text(_footerPill.transform, "Text", 26, TextAnchor.MiddleCenter);
            _footer.color = UIKit.Muted;
            UIKit.Stretch(_footer.rectTransform, 12);

            _replay = UIKit.Button(t, "Replay", Strings.Get("btn_replay"), 28, () => Speech.Say(_spoken), ButtonStyle.Ghost);
            UIKit.Place((RectTransform)_replay.transform, sizePx.x - 500, sizePx.y - 124, 170, 84);
            _main = UIKit.Button(t, "Main", "", 34, () => _onMain?.Invoke());
            UIKit.Place((RectTransform)_main.transform, sizePx.x - 310, sizePx.y - 128, 246, 92);
            SetFooter("");
        }

        /// <summary>Show text (spoken aloud). <paramref name="button"/> null hides the main button.</summary>
        public void Show(string title, string body, string button, Action onMain, bool speak = true)
        {
            Build();
            bool changed = _body.text != (body ?? "") || _title.text != (title ?? "");
            _canvas.gameObject.SetActive(true);
            if (changed) _fx.Play();
            _title.text = title ?? "";
            _body.text = body ?? "";
            SetFooter("");
            _spoken = body;
            _onMain = onMain;
            _main.gameObject.SetActive(button != null);
            _main.interactable = true;
            if (button != null) UIKit.SetLabel(_main, button);
            _replay.gameObject.SetActive(!string.IsNullOrEmpty(body));
            if (speak) Speech.Say(body);
        }

        public void SetFooter(string text)
        {
            if (!_footer) return;
            _footer.text = text ?? "";
            _footerPill.gameObject.SetActive(!string.IsNullOrEmpty(text));
        }

        public void SetMainInteractable(bool on) { if (_main) _main.interactable = on; }
        public void PressMain() { if (MainInteractable) _onMain?.Invoke(); } // tests / keyboard
        public void Hide() { if (_canvas) _canvas.gameObject.SetActive(false); }
    }
}
