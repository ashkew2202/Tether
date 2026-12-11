// Card entrance animation for the VR panels (see UIKit).
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Tether.UI
{
    /// <summary>Cards fade and rise in when shown; Play() replays it when the content changes.</summary>
    public class PanelFx : MonoBehaviour
    {
        CanvasGroup _g;
        Vector3 _home;
        float _t = 1f;
        const float Dur = 0.28f, Rise = 30f; // px

        void Awake() { _g = GetComponent<CanvasGroup>(); _home = transform.localPosition; }
        void OnEnable() => Play();

        public void Play()
        {
            if (!_g) Awake();
            _t = 0;
            Apply(0);
        }

        void Update()
        {
            if (_t >= 1f) return;
            _t = Mathf.Min(1f, _t + Time.unscaledDeltaTime / Dur);
            Apply(1f - Mathf.Pow(1f - _t, 3f)); // ease out
        }

        void Apply(float k)
        {
            _g.alpha = k;
            transform.localPosition = _home + transform.localRotation * Vector3.down * ((1f - k) * Rise / UIKit.PixelsPerMetre);
        }
    }
}
