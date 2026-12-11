// One questionnaire item at a time: the question, a row of scale buttons (1..7) pressed with the
// controller ray or a fingertip, end labels. Response time runs from the item appearing to the press.
using System;
using System.Collections.Generic;
using Tether.Flow;
using UnityEngine;
using UnityEngine.UI;

namespace Tether.UI
{
    public class QuestionnairePanel : MonoBehaviour
    {
        public Vector2 sizePx = new(1160, 560);

        Canvas _canvas;
        PanelFx _fx;
        Text _counter, _question, _labelMin, _labelMax;
        readonly List<Button> _buttons = new();
        QuestionnaireItem[] _items;
        int _i;
        double _shownAt;
        Action<QuestionnaireItem, int, long> _onAnswer;
        Action _onDone;

        public bool Visible => _canvas && _canvas.gameObject.activeSelf;
        public QuestionnaireItem CurrentItem => _items != null && _i < _items.Length ? _items[_i] : null;

        void Awake() => Build();

        void Build()
        {
            if (_canvas) return;
            _canvas = UIKit.Canvas("Questionnaire Canvas", transform, sizePx, Vector3.zero);
            _fx = _canvas.GetComponent<PanelFx>();
            var t = _canvas.transform;
            _counter = UIKit.Text(t, "Counter", 28, TextAnchor.MiddleLeft, FontStyle.Bold);
            _counter.color = UIKit.Accent;
            UIKit.Place(_counter.rectTransform, 64, 44, sizePx.x - 128, 40);
            _question = UIKit.Text(t, "Question", 40, TextAnchor.UpperLeft);
            UIKit.Place(_question.rectTransform, 64, 100, sizePx.x - 128, 220);
            _labelMin = UIKit.Text(t, "LabelMin", 24, TextAnchor.UpperLeft);
            _labelMin.color = UIKit.Muted;
            UIKit.Place(_labelMin.rectTransform, 64, sizePx.y - 92, 440, 60);
            _labelMax = UIKit.Text(t, "LabelMax", 24, TextAnchor.UpperRight);
            _labelMax.color = UIKit.Muted;
            UIKit.Place(_labelMax.rectTransform, sizePx.x - 504, sizePx.y - 92, 440, 60);
        }

        public void Show(QuestionnaireItem[] items, Action<QuestionnaireItem, int, long> onAnswer, Action onDone)
        {
            Build();
            _items = items ?? new QuestionnaireItem[0];
            _onAnswer = onAnswer;
            _onDone = onDone;
            _i = 0;
            _canvas.gameObject.SetActive(true);
            if (_items.Length == 0) { Hide(); onDone?.Invoke(); return; }
            ShowItem();
        }

        void ShowItem()
        {
            var it = _items[_i];
            _fx.Play();
            _counter.text = $"{_i + 1} / {_items.Length}";
            _question.text = it.text;
            _labelMin.text = it.label_min;
            _labelMax.text = it.label_max;
            foreach (var b in _buttons) Destroy(b.gameObject);
            _buttons.Clear();
            int n = it.scale_max - it.scale_min + 1;
            float w = 112, gap = (sizePx.x - 128 - n * w) / Mathf.Max(1, n - 1);
            for (int k = 0; k < n; k++)
            {
                int value = it.scale_min + k;
                var b = UIKit.Button(_canvas.transform, "Answer " + value, value.ToString(), 40, () => Answer(value), ButtonStyle.Round);
                UIKit.Place((RectTransform)b.transform, 64 + k * (w + gap), sizePx.y - 228, w, w);
                _buttons.Add(b);
            }
            _shownAt = Time.realtimeSinceStartupAsDouble;
            Speech.Say(it.text);
        }

        /// <summary>Record an answer for the current item (button press, or tests).</summary>
        public void Answer(int value)
        {
            var it = CurrentItem;
            if (it == null) return;
            long rt = (long)Math.Round((Time.realtimeSinceStartupAsDouble - _shownAt) * 1000.0);
            _onAnswer?.Invoke(it, value, rt);
            _i++;
            if (_i < _items.Length) ShowItem();
            else { Hide(); _onDone?.Invoke(); }
        }

        public void Hide() { if (_canvas) _canvas.gameObject.SetActive(false); }
    }
}
