// High-immersion life: birds chirping from the trees now and then.
using UnityEngine;

namespace Tether.World
{
    /// <summary>Plays a short clip from this point now and then (spatial).</summary>
    [RequireComponent(typeof(AudioSource))]
    public class Chirper : MonoBehaviour
    {
        public float minGap = 4f, maxGap = 11f;
        AudioSource _src;
        float _next;

        void Awake()
        {
            _src = GetComponent<AudioSource>();
            _next = Time.time + Random.Range(1f, maxGap);
        }

        void Update()
        {
            if (Time.time < _next) return;
            _next = Time.time + Random.Range(minGap, maxGap);
            _src.pitch = Random.Range(0.9f, 1.15f);
            _src.Play();
        }
    }
}
