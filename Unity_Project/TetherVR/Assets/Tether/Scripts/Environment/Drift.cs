// High-immersion life: clouds and distant islands slowly circling the island.
using UnityEngine;

namespace Tether.World
{
    /// <summary>Slowly circles the island (clouds, distant islands).</summary>
    public class Drift : MonoBehaviour
    {
        public float degreesPerSecond = 0.6f;
        public float bobAmplitude = 0.4f, bobPeriod = 14f;
        Vector3 _start;
        float _phase;

        void Start() { _start = transform.position; _phase = Random.value * 10f; }

        void Update()
        {
            float t = Time.time;
            var p = Quaternion.Euler(0, degreesPerSecond * t, 0) * new Vector3(_start.x, 0, _start.z);
            p.y = _start.y + bobAmplitude * Mathf.Sin((t + _phase) * 2f * Mathf.PI / bobPeriod);
            transform.position = p;
        }
    }
}
