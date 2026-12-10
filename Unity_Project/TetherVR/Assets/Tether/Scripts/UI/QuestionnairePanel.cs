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
        public Vector2 sizePx = new(1200, 640);

        Canvas _canvas;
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
            var t = _canvas.transform;
            _counter = UIKit.Text(t, "Counter", 28, TextAnchor.UpperLeft, FontStyle.Bold);
            UIKit.Place(_counter.rectTransform, 56, 40, sizePx.x - 112, 40);
            _question = UIKit.Text(t, "Question", 40, TextAnchor.UpperLeft);
            UIKit.Place(_question.rectTransform, 56, 96, sizePx.x - 112, 260);
            _labelMin = UIKit.Text(t, "LabelMin", 26, TextAnchor.UpperLeft, FontStyle.Italic);
            UIKit.Place(_labelMin.rectTransform, 56, sizePx.y - 110, 420, 80);
            _labelMax = UIKit.Text(t, "LabelMax", 26, TextAnchor.UpperRight, FontStyle.Italic);
            UIKit.Place(_labelMax.rectTransform, sizePx.x - 476, sizePx.y - 110, 420, 80);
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
            _counter.text = $"Question {_i + 1} of {_items.Length}";
            _question.text = it.text;
            _labelMin.text = $"{it.scale_min} = {it.label_min}";
            _labelMax.text = $"{it.label_max} = {it.scale_max}";
            foreach (var b in _buttons) Destroy(b.gameObject);
            _buttons.Clear();
            int n = it.scale_max - it.scale_min + 1;
            float w = 120, gap = (sizePx.x - 112 - n * w) / Mathf.Max(1, n - 1);
            for (int k = 0; k < n; k++)
            {
                int value = it.scale_min + k;
                var b = UIKit.Button(_canvas.transform, "Answer " + value, value.ToString(), 44, () => Answer(value));
                UIKit.Place((RectTransform)b.transform, 56 + k * (w + gap), sizePx.y - 250, w, 120);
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
