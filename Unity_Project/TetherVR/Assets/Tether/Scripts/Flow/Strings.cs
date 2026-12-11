// Participant-facing text, from Resources/strings_<lang>.json ({"items":[{"key","text"}]}).
// Same text in both immersion conditions. Only English for now.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Tether.Flow
{
    public static class Strings
    {
        [Serializable] class Item { public string key, text; }
        [Serializable] class Table { public Item[] items; }

        static Dictionary<string, string> _t;
        public static string Language { get; private set; } = "en";

        public static void Load(string lang = "en")
        {
            Language = lang;
            var asset = Resources.Load<TextAsset>("strings_" + lang);
            _t = Parse(asset ? asset.text : "{\"items\":[]}");
        }

        public static Dictionary<string, string> Parse(string json)
        {
            var d = new Dictionary<string, string>();
            var t = JsonUtility.FromJson<Table>(json);
            if (t?.items != null) foreach (var i in t.items) if (!string.IsNullOrEmpty(i.key)) d[i.key] = i.text ?? "";
            return d;
        }

        /// <summary>The text for a key; a visible placeholder when missing so a gap is noticed in testing.</summary>
        public static string Get(string key)
        {
            if (_t == null) Load(Language);
            return key != null && _t.TryGetValue(key, out var v) ? v : $"[{key}]";
        }

        public static bool Has(string key)
        {
            if (_t == null) Load(Language);
            return key != null && _t.ContainsKey(key);
        }
    }

    [Serializable]
    public class QuestionnaireItem
    {
        public string id, text, label_min, label_max;
        public int scale_min = 1, scale_max = 7;
    }

    [Serializable]
    public class Questionnaire
    {
        public string name;
        public QuestionnaireItem[] items;

        public static Questionnaire Load(string resource = "questionnaire_sus")
        {
            var a = Resources.Load<TextAsset>(resource);
            return a ? JsonUtility.FromJson<Questionnaire>(a.text) : new Questionnaire { items = new QuestionnaireItem[0] };
        }
    }
}
