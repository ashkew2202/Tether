// Reads instructions aloud. Plays the recorded voice-over clip for the exact text (Resources/Voice,
// made by Tether/Build Voice-over), same on the Quest and over Link; falls back to Android
// TextToSpeech on the Quest if a line has no clip.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Tether.Flow
{
    public static class Speech
    {
        public static bool Enabled = true;
        public static string LastSpoken { get; private set; }

        static AndroidJavaObject _tts;
        static bool _ready;
        static string _pending;

        class InitListener : AndroidJavaProxy
        {
            public InitListener() : base("android.speech.tts.TextToSpeech$OnInitListener") { }

            // called on an Android thread
            void onInit(int status)
            {
                _ready = status == 0; // TextToSpeech.SUCCESS
                if (!_ready) { Debug.LogWarning("[Tether] speech: TextToSpeech init failed " + status); return; }
                try
                {
                    using var locale = new AndroidJavaClass("java.util.Locale");
                    _tts.Call<int>("setLanguage", locale.GetStatic<AndroidJavaObject>("UK"));
                    _tts.Call<int>("setSpeechRate", 0.95f);
                }
                catch (Exception e) { Debug.LogWarning("[Tether] speech: " + e.Message); }
                if (_pending != null) { var p = _pending; _pending = null; Speak(p); }
            }
        }

        public static string Normalise(string t) => (t ?? "").Replace("\n", " ").Replace("  ", " ").Trim();

        static Dictionary<string, string> _clips;
        static AudioSource _voice;

        static bool PlayClip(string text)
        {
            if (_clips == null)
            {
                _clips = new Dictionary<string, string>();
                var idx = Resources.Load<TextAsset>("Voice/index");
                if (idx) foreach (var it in JsonUtility.FromJson<VoiceIndex>(idx.text).items) _clips[it.text] = it.clip;
            }
            if (!_clips.TryGetValue(Normalise(text), out var name)) return false;
            var clip = Resources.Load<AudioClip>("Voice/" + name);
            if (!clip) return false;
            if (!_voice)
            {
                var go = new GameObject("Tether Voice");
                UnityEngine.Object.DontDestroyOnLoad(go);
                _voice = go.AddComponent<AudioSource>();
                _voice.spatialBlend = 0f;   // instructions sound the same wherever the participant looks
                _voice.playOnAwake = false;
            }
            _voice.Stop();
            _voice.clip = clip;
            _voice.Play();
            return true;
        }

        public static void Say(string text)
        {
            if (!Enabled || string.IsNullOrWhiteSpace(text)) return;
            LastSpoken = text;
            Stop();
            if (PlayClip(text)) return;
            if (Application.platform != RuntimePlatform.Android)
            {
                Debug.Log("[Tether] say: " + text);
                return;
            }
            try
            {
                if (_tts == null)
                {
                    using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                    var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                    _tts = new AndroidJavaObject("android.speech.tts.TextToSpeech", activity, new InitListener());
                }
                if (!_ready) { _pending = text; return; }
                Speak(text);
            }
            catch (Exception e) { Debug.LogWarning("[Tether] speech: " + e.Message); }
        }

        public static void Stop()
        {
            _pending = null;
            if (_voice) _voice.Stop();
            try { if (_ready) _tts?.Call<int>("stop"); } catch { /* not Android */ }
        }

        static void Speak(string text)
        {
            // QUEUE_FLUSH = 0: a new instruction replaces whatever was being read
            _tts.Call<int>("speak", text.Replace("\n", " "), 0, null, "tether");
        }
    }

    [Serializable] public class VoiceItem { public string text, clip; }
    [Serializable] public class VoiceIndex { public List<VoiceItem> items; }
}
