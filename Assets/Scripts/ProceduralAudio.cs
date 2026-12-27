using System.Collections.Generic;
using UnityEngine;

namespace IronManGame
{
    /// <summary>
    /// All sound effects are synthesized in code (no audio files),
    /// mirroring the Godot version: cave drips, forge crackle,
    /// generator hum, metal clanks, repulsor zaps, alarms.
    /// </summary>
    public class ProceduralAudio : MonoBehaviour
    {
        private const int SampleRate = 22050;
        private readonly Dictionary<string, AudioClip> _clips =
            new Dictionary<string, AudioClip>();
        private AudioSource[] _pool;
        private int _poolIndex;
        private readonly System.Random _rng = new System.Random(12345);

        private void Awake()
        {
            _pool = new AudioSource[10];
            for (int i = 0; i < _pool.Length; i++)
            {
                _pool[i] = gameObject.AddComponent<AudioSource>();
                _pool[i].playOnAwake = false;
                _pool[i].spatialBlend = 0f;
            }
            BuildClips();
        }

        public void Play(string name, float pitch = 1f, float volumeDb = 0f)
        {
            AudioClip clip;
            if (!_clips.TryGetValue(name, out clip)) return;
            AudioSource src = _pool[_poolIndex];
            _poolIndex = (_poolIndex + 1) % _pool.Length;
            src.clip = clip;
            src.pitch = pitch;
            src.volume = Mathf.Clamp01(Mathf.Pow(10f, volumeDb / 20f)) * 0.9f;
            src.Play();
        }

        /// <summary>Creates a looping positional source (forge, generator).</summary>
        public AudioSource MakeLoop(string clipName, Vector3 position,
            float volume, float maxDistance)
        {
            var go = new GameObject("Loop_" + clipName);
            go.transform.position = position;
            var src = go.AddComponent<AudioSource>();
            AudioClip clip;
            if (_clips.TryGetValue(clipName, out clip)) src.clip = clip;
            src.loop = true;
            src.volume = volume;
            src.spatialBlend = 1f;
            src.minDistance = 2f;
            src.maxDistance = maxDistance;
            src.rolloffMode = AudioRolloffMode.Linear;
            src.Play();
            return src;
        }

        // ---------------------------------------------------------- synth

        private AudioClip MakeClip(string name, float[] samples)
        {
            var clip = AudioClip.Create(name, samples.Length, 1, SampleRate, false);
            clip.SetData(samples, 0);
            _clips[name] = clip;
            return clip;
        }

        private float[] Tone(float freq, float duration, float volume,
            float slideTo = 0f)
        {
            int n = (int)(duration * SampleRate);
            var s = new float[n];
            float phase = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / n;
                float f = slideTo > 0f ? Mathf.Lerp(freq, slideTo, t) : freq;
                phase += 2f * Mathf.PI * f / SampleRate;
                float env = Mathf.Sin(Mathf.PI * Mathf.Min(1f, t * 1.15f));
                s[i] = Mathf.Sin(phase) * volume * env * (1f - t * 0.55f);
            }
            return s;
        }

        private float[] Noise(float duration, float volume, float smooth,
            bool loopable = false)
        {
            int n = (int)(duration * SampleRate);
            var s = new float[n];
            float state = 0f;
            for (int i = 0; i < n; i++)
            {
                float white = (float)(_rng.NextDouble() * 2.0 - 1.0);
                state = Mathf.Lerp(white, state, smooth);
                float env = loopable ? 1f
                    : Mathf.Sin(Mathf.PI * Mathf.Min(1f, (float)i / n * 1.1f));
                s[i] = state * volume * env;
            }
            if (loopable && n > 8)
            {
                // Crossfade tail into head so the loop point is inaudible.
                int fade = n / 4;
                for (int i = 0; i < fade; i++)
                {
                    float w = (float)i / fade;
                    s[i] = Mathf.Lerp(s[n - fade + i], s[i], w);
                }
            }
            return s;
        }

        private float[] Mix(params float[][] parts)
        {
            int len = 0;
            foreach (float[] p in parts) len = Mathf.Max(len, p.Length);
            var s = new float[len];
            foreach (float[] p in parts)
                for (int i = 0; i < p.Length; i++)
                    s[i] = Mathf.Clamp(s[i] + p[i], -1f, 1f);
            return s;
        }

        private float[] Clank()
        {
            // Inharmonic metal partials with fast decay.
            float[] partials = { 523f, 1244f, 1875f, 2637f, 3520f };
            float[] gains = { 0.50f, 0.34f, 0.26f, 0.16f, 0.09f };
            int n = (int)(0.45f * SampleRate);
            var s = new float[n];
            for (int p = 0; p < partials.Length; p++)
            {
                float decay = 6f + p * 5f;
                for (int i = 0; i < n; i++)
                {
                    float t = (float)i / SampleRate;
                    s[i] += Mathf.Sin(2f * Mathf.PI * partials[p] * t)
                        * gains[p] * Mathf.Exp(-decay * t);
                }
            }
            for (int i = 0; i < n; i++) s[i] = Mathf.Clamp(s[i] * 0.8f, -1f, 1f);
            return s;
        }

        private float[] Drip()
        {
            float[] main = Tone(1180f, 0.22f, 0.5f, 420f);
            int n = (int)(0.9f * SampleRate);
            var s = new float[n];
            // Two quieter echoes, like a wet cave.
            int[] offsets = { 0, (int)(0.28f * SampleRate), (int)(0.55f * SampleRate) };
            float[] gains = { 1f, 0.35f, 0.16f };
            for (int e = 0; e < offsets.Length; e++)
                for (int i = 0; i < main.Length && offsets[e] + i < n; i++)
                    s[offsets[e] + i] += main[i] * gains[e];
            return s;
        }

        private float[] Alarm()
        {
            int n = (int)(0.8f * SampleRate);
            var s = new float[n];
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / SampleRate;
                float f = (t % 0.4f) < 0.2f ? 740f : 554f;
                float env = Mathf.Min(1f, t * 12f) * Mathf.Min(1f, (0.8f - t) * 8f);
                s[i] = Mathf.Sin(2f * Mathf.PI * f * t) * 0.32f * env;
            }
            return s;
        }

        private float[] Hum()
        {
            int n = (int)(2.0f * SampleRate);
            var s = new float[n];
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / SampleRate;
                s[i] = (Mathf.Sin(2f * Mathf.PI * 60f * t) * 0.5f
                    + Mathf.Sin(2f * Mathf.PI * 120f * t) * 0.22f
                    + Mathf.Sin(2f * Mathf.PI * 180f * t) * 0.08f) * 0.5f;
            }
            return s; // integer cycles at 60/120/180 Hz over 2 s: loops cleanly
        }

        private void BuildClips()
        {
            MakeClip("pickup", Tone(880f, 0.18f, 0.5f, 1320f));
            MakeClip("build", Mix(Tone(220f, 0.5f, 0.4f, 440f), Clank()));
            MakeClip("clank", Clank());
            MakeClip("equip", Mix(Tone(180f, 0.45f, 0.45f, 520f), Clank()));
            MakeClip("step", Noise(0.12f, 0.5f, 0.72f));
            MakeClip("hit", Tone(140f, 0.2f, 0.6f, 70f));
            MakeClip("flame", Noise(0.35f, 0.55f, 0.45f));
            MakeClip("repulsor", Tone(1500f, 0.28f, 0.5f, 300f));
            MakeClip("thruster", Noise(0.7f, 0.5f, 0.55f));
            MakeClip("turret", Tone(980f, 0.12f, 0.45f, 240f));
            MakeClip("door", Mix(Noise(0.8f, 0.6f, 0.6f), Clank()));
            MakeClip("alarm", Alarm());
            MakeClip("drip", Drip());
            MakeClip("crackle", Noise(0.09f, 0.4f, 0.15f));
            MakeClip("ring", Tone(1046f, 0.6f, 0.5f, 1568f));
            MakeClip("win", Mix(
                Tone(523f, 0.9f, 0.4f), Tone(659f, 0.9f, 0.32f),
                Tone(784f, 0.9f, 0.32f), Tone(1046f, 0.9f, 0.28f)));
            MakeClip("weld", Mix(Noise(0.85f, 0.42f, 0.12f),
                Tone(2400f, 0.85f, 0.05f, 1800f)));
            MakeClip("machinery", Mix(Noise(1.6f, 0.30f, 0.86f),
                Tone(72f, 1.6f, 0.22f), Clank()));
            MakeClip("forge_loop", Noise(2.5f, 0.5f, 0.82f, true));
            MakeClip("hum_loop", Hum());
        }
    }
}
