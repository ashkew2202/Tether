// Reads instructions aloud with Android's built-in TextToSpeech (on the Quest). Elsewhere it only logs.
using System;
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

        public static void Say(string text)
        {
            if (!Enabled || string.IsNullOrWhiteSpace(text)) return;
            LastSpoken = text;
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
            try { if (_ready) _tts?.Call<int>("stop"); } catch { /* not Android */ }
        }

        static void Speak(string text)
        {
            // QUEUE_FLUSH = 0: a new instruction replaces whatever was being read
            _tts.Call<int>("speak", text.Replace("\n", " "), 0, null, "tether");
        }
    }
}
