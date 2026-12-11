// Records every spoken instruction and questionnaire item to a WAV clip with the Windows speech voice,
// so the Quest and the Link build play the identical voice-over (no device text-to-speech needed).
//   menu Tether/Build Voice-over   or   -executeMethod Tether.EditorTools.VoiceBuilder.Build
// Output: Assets/Tether/Resources/Voice/voice_NNN.wav + index.json (exact text -> clip name).
// Re-run after changing strings_en.json or the questionnaire.
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Tether.Flow;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Tether.EditorTools
{
    public static class VoiceBuilder
    {
        const string OutDir = "Assets/Tether/Resources/Voice";
        const string Voice = "Microsoft Zira Desktop";
        // panel strings that are labels or status lines, never read aloud
        static readonly HashSet<string> Silent = new() { "task_running", "paused", "break_wait", "input_hold" };

        [MenuItem("Tether/Build Voice-over")]
        public static void Build()
        {
            var texts = new List<string>();
            void Add(string t)
            {
                t = Speech.Normalise(t);
                if (t.Length > 0 && !texts.Contains(t)) texts.Add(t);
            }
            var strings = JsonUtility.FromJson<StringTable>(File.ReadAllText("Assets/Tether/Resources/strings_en.json"));
            foreach (var it in strings.items)
                if (!it.key.StartsWith("btn_") && !Silent.Contains(it.key)) Add(it.text);
            var q = JsonUtility.FromJson<QuestionTable>(File.ReadAllText("Assets/Tether/Resources/questionnaire_sus.json"));
            foreach (var it in q.items) Add(it.text);

            Directory.CreateDirectory(OutDir);
            foreach (var f in Directory.GetFiles(OutDir, "voice_*.wav*")) File.Delete(f);

            var script = new StringBuilder();
            script.AppendLine("Add-Type -AssemblyName System.Speech");
            script.AppendLine("$s = New-Object System.Speech.Synthesis.SpeechSynthesizer");
            script.AppendLine($"try {{ $s.SelectVoice('{Voice}') }} catch {{ }}");
            script.AppendLine("$s.Rate = -1");
            script.AppendLine("$fmt = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(22050, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)");
            var index = new VoiceIndex { items = new List<VoiceItem>() };
            string full = Path.GetFullPath(OutDir);
            for (int i = 0; i < texts.Count; i++)
            {
                string name = $"voice_{i + 1:000}";
                index.items.Add(new VoiceItem { text = texts[i], clip = name });
                string wav = Path.Combine(full, name + ".wav").Replace("'", "''");
                string say = texts[i].Replace("'", "''");
                script.AppendLine($"$s.SetOutputToWaveFile('{wav}', $fmt); $s.Speak('{say}')");
            }
            script.AppendLine("$s.SetOutputToNull(); $s.Dispose()");
            string ps1 = Path.Combine(Path.GetTempPath(), "tether_voice.ps1");
            File.WriteAllText(ps1, script.ToString(), new UTF8Encoding(true));

            var psi = new ProcessStartInfo(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -File \"{ps1}\"")
            { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
            using (var p = Process.Start(psi))
            {
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0 || err.Length > 0) Debug.LogError("[Tether] voice: " + err);
            }
            File.WriteAllText(Path.Combine(OutDir, "index.json"), JsonUtility.ToJson(index, true));
            AssetDatabase.Refresh();
            Debug.Log($"[Tether] voice-over: {texts.Count} clips in {OutDir}");
        }

        [System.Serializable] class StringItem { public string key, text; }
        [System.Serializable] class StringTable { public StringItem[] items; }
        [System.Serializable] class QuestionItem { public string id, text; }
        [System.Serializable] class QuestionTable { public QuestionItem[] items; }
    }
}
