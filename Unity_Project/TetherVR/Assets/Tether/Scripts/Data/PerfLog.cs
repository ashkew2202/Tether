// Every 5 s writes frame rate, CPU main-thread and GPU frame times to the player log, so a slow
// session can be told apart: CPU-bound (scripts, physics, logging) or GPU-bound (rendering).
using UnityEngine;

namespace Tether.Data
{
    public class PerfLog : MonoBehaviour
    {
        public float interval = 5f;
        readonly FrameTiming[] _t = new FrameTiming[1];
        float _next, _start;
        int _frames;
        double _cpu, _gpu;
        int _timed;

        void Start() { _start = Time.unscaledTime; _next = _start + interval; }

        void Update()
        {
            _frames++;
            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, _t) > 0)
            {
                _cpu += _t[0].cpuMainThreadFrameTime;
                _gpu += _t[0].gpuFrameTime;
                _timed++;
            }
            if (Time.unscaledTime < _next) return;
            float span = Time.unscaledTime - _start;
            Debug.Log(_timed > 0
                ? $"[Tether] perf: {_frames / span:F1} fps, cpu main {_cpu / _timed:F1} ms, gpu {_gpu / _timed:F1} ms, refresh {UnityEngine.XR.XRDevice.refreshRate:F0} Hz"
                : $"[Tether] perf: {_frames / span:F1} fps (frame timing stats unavailable)");
            _start = Time.unscaledTime;
            _next = _start + interval;
            _frames = 0; _cpu = 0; _gpu = 0; _timed = 0;
        }
    }
}
