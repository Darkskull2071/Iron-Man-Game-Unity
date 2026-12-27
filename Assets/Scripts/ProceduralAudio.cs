using System.Collections.Generic;
using UnityEngine;

namespace IronManGame
{
    /// <summary>
    /// All sound is synthesized in code (no audio files): cave
    /// ambience and drips, forge crackle, generator hum, machinery,
    /// welding, suit-build clanks, footsteps, UI ticks, objective
    /// sting, repulsor zaps and alarms.
    ///
    /// Level policy (v0.1.14 polish): generators sum raw (no hard
    /// clamp while mixing), every clip is soft-clipped above a
    /// 0.75 knee and then peak-normalized to an explicit per-clip
    /// target in BuildClips, so relative balance is deterministic
    /// regardless of how a clip was synthesized. Play applies a
    /// 0.8 master headroom factor so a few overlapping voices do
    /// not sum straight into clipping at the listener.
    ///
    /// Pause policy: the game pauses with Time.timeScale = 0 and
    /// AudioSources ignore timeScale, so this component watches
    /// timeScale itself and ducks all loops (forge, hum, cave bed)
    /// to 12 percent while paused. UI ticks still play at full
    /// level so pause-menu buttons can click. No call-site change
    /// is needed for that; SetMuted / MasterVolume are available
    /// if a mute key or volume option is added later.
    /// </summary>
    public class ProceduralAudio : MonoBehaviour
    {
        private const int SampleRate = 22050;
        private const float MasterHeadroom = 0.8f;
        private const float PausedLoopDuck = 0.12f;
        private const float CaveAmbienceVolume = 0.18f;

        private readonly Dictionary<string, AudioClip> _clips =
            new Dictionary<string, AudioClip>();
        private readonly Dictionary<string, float> _lastPlay =
            new Dictionary<string, float>();
        private readonly List<AudioSource> _loops =
            new List<AudioSource>();
        private readonly List<float> _loopBaseVolumes =
            new List<float>();
        private readonly System.Random _rng = new System.Random(12345);

        private AudioSource[] _pool;
        private float[] _poolStartedAt;
        private string[] _poolNames;
        private AudioSource _caveSource;
        private float _caveFade;
        private float _masterVolume = 1f;
        private bool _muted;
        private bool _paused;

        private void Awake()
        {
            _pool = new AudioSource[12];
            _poolStartedAt = new float[_pool.Length];
            _poolNames = new string[_pool.Length];
            for (int i = 0; i < _pool.Length; i++)
            {
                _pool[i] = gameObject.AddComponent<AudioSource>();
                _pool[i].playOnAwake = false;
                _pool[i].spatialBlend = 0f;
                _pool[i].dopplerLevel = 0f;
            }
            BuildClips();
            StartCaveAmbience();
        }

        private void OnDestroy()
        {
            // Runtime-created clips are not freed by a scene reload
            // on their own; without this, every restart / main-menu
            // trip would leak another full set of clips.
            foreach (KeyValuePair<string, AudioClip> pair in _clips)
            {
                if (pair.Value != null) Destroy(pair.Value);
            }
            _clips.Clear();
        }

        private void Update()
        {
            // Cheap state check only; no allocations per frame.
            bool paused = Time.timeScale < 0.01f;
            if (paused != _paused)
            {
                _paused = paused;
                ApplyLoopVolumes();
                ApplyPoolPause();
            }
            if (_caveFade < 1f)
            {
                _caveFade = Mathf.Min(1f,
                    _caveFade + Time.unscaledDeltaTime / 2.5f);
                ApplyLoopVolumes();
            }
        }

        // ------------------------------------------------------ public API

        public bool HasClip(string name)
        {
            return name != null && _clips.ContainsKey(name);
        }

        public void Play(string name, float pitch = 1f, float volumeDb = 0f)
        {
            AudioClip clip;
            if (name == null || !_clips.TryGetValue(name, out clip)) return;
            if (_pool == null) return;

            float now = Time.realtimeSinceStartup;
            float minInterval = MinRetriggerInterval(name);
            if (minInterval > 0f)
            {
                float last;
                if (_lastPlay.TryGetValue(name, out last)
                    && now - last < minInterval)
                    return;
                _lastPlay[name] = now;
            }

            int voice = PickVoice(now);
            _poolNames[voice] = name;
            AudioSource src = _pool[voice];
            src.clip = clip;
            src.pitch = Mathf.Clamp(pitch, 0.3f, 2.5f);
            float linear = Mathf.Pow(10f,
                Mathf.Clamp(volumeDb, -40f, 6f) / 20f);
            src.volume = Mathf.Clamp01(
                linear * MasterHeadroom * _masterVolume);
            src.mute = _muted;
            src.priority = PriorityFor(name);
            src.Play();
        }

        /// <summary>UI button click (needs the UiBuilder hookup).</summary>
        public void PlayUiClick()
        {
            Play("ui_click", 0.97f + (float)_rng.NextDouble() * 0.06f, -2f);
        }

        /// <summary>UI button hover tick (needs the UiBuilder hookup).</summary>
        public void PlayUiHover()
        {
            Play("ui_hover", 0.98f + (float)_rng.NextDouble() * 0.04f, -4f);
        }

        /// <summary>
        /// Objective-changed sting. The clip carries a 0.3 s lead-in
        /// of silence so it lands just after a build clank instead
        /// of stacking on top of it.
        /// </summary>
        public void PlayObjective()
        {
            Play("objective", 1f, -3f);
        }

        /// <summary>
        /// Footstep for a suit index (0 = bare, 1 = Mark I,
        /// 2 = Mark II, 3 = Mark III). Replaces the pitch table
        /// plus suit-1 clank overlay at the call site if adopted;
        /// the plain "step" clip is improved either way.
        /// </summary>
        public void PlayFootstep(int suit, bool sprinting)
        {
            float jitter = 0.94f + (float)_rng.NextDouble() * 0.12f;
            float sprintDb = sprinting ? 1f : -1f;
            if (suit <= 0)
            {
                Play("step", jitter, sprintDb);
            }
            else if (suit == 1)
            {
                Play("step_metal", 0.68f * jitter, 2f + sprintDb);
                Play("clank", 0.7f + (float)_rng.NextDouble() * 0.15f, -15f);
            }
            else if (suit == 2)
            {
                Play("step_metal", 0.92f * jitter, sprintDb);
            }
            else
            {
                Play("step_metal", 0.84f * jitter, 1f + sprintDb);
            }
        }

        public void SetMuted(bool muted)
        {
            _muted = muted;
            if (_pool != null)
            {
                for (int i = 0; i < _pool.Length; i++)
                    _pool[i].mute = muted;
            }
            for (int i = 0; i < _loops.Count; i++)
                _loops[i].mute = muted;
            if (_caveSource != null) _caveSource.mute = muted;
        }

        public bool IsMuted
        {
            get { return _muted; }
        }

        public float MasterVolume
        {
            get { return _masterVolume; }
            set
            {
                _masterVolume = Mathf.Clamp01(value);
                ApplyLoopVolumes();
            }
        }

        /// <summary>Creates a looping positional source (forge, generator).</summary>
        public AudioSource MakeLoop(string clipName, Vector3 position,
            float volume, float maxDistance)
        {
            var go = new GameObject("Loop_" + clipName);
            go.transform.position = position;
            var src = go.AddComponent<AudioSource>();
            AudioClip clip;
            if (_clips.TryGetValue(clipName, out clip))
            {
                src.clip = clip;
                // Random phase so co-located loops never sync up.
                src.time = (float)_rng.NextDouble() * clip.length;
            }
            else
            {
                Debug.LogWarning("ProceduralAudio: unknown loop clip '"
                    + clipName + "'");
            }
            src.loop = true;
            src.spatialBlend = 1f;
            src.dopplerLevel = 0f;
            src.priority = 200;
            src.minDistance = 2.5f;
            src.maxDistance = Mathf.Max(3f, maxDistance);
            src.rolloffMode = AudioRolloffMode.Linear;
            src.mute = _muted;
            _loops.Add(src);
            _loopBaseVolumes.Add(Mathf.Clamp01(volume));
            ApplyLoopVolumes();
            src.Play();
            return src;
        }

        // ------------------------------------------------------ internals

        private void StartCaveAmbience()
        {
            // Non-positional cave bed, started here so it needs no
            // call site. Fades in over 2.5 s (see Update) and ducks
            // with the other loops while paused. It is audible on
            // the title screen, like the forge and hum loops
            // already were; lower CaveAmbienceVolume to taste.
            AudioClip clip;
            if (!_clips.TryGetValue("cave_loop", out clip)) return;
            _caveSource = gameObject.AddComponent<AudioSource>();
            _caveSource.clip = clip;
            _caveSource.loop = true;
            _caveSource.spatialBlend = 0f;
            _caveSource.dopplerLevel = 0f;
            _caveSource.priority = 210;
            _caveSource.mute = _muted;
            _caveSource.volume = 0f;
            _caveSource.Play();
        }

        private void ApplyLoopVolumes()
        {
            float duck = _paused ? PausedLoopDuck : 1f;
            for (int i = 0; i < _loops.Count; i++)
            {
                if (_loops[i] != null)
                    _loops[i].volume = _loopBaseVolumes[i]
                        * _masterVolume * duck;
            }
            if (_caveSource != null)
            {
                _caveSource.volume = CaveAmbienceVolume * _caveFade
                    * _masterVolume * duck;
            }
        }

        private void ApplyPoolPause()
        {
            // Freeze gameplay one-shots (a 3 s weld should not
            // finish under the pause menu); UI ticks keep working.
            if (_pool == null) return;
            for (int i = 0; i < _pool.Length; i++)
            {
                string clipName = _poolNames[i];
                if (clipName != null && clipName.StartsWith("ui_"))
                    continue;
                if (_paused)
                {
                    if (_pool[i].isPlaying) _pool[i].Pause();
                }
                else
                {
                    _pool[i].UnPause();
                }
            }
        }

        private int PickVoice(float now)
        {
            // Prefer a free voice; only steal when all are busy,
            // and then steal the one that has been playing longest
            // (the old round-robin could cut a weld or win sting
            // to play a footstep).
            int oldest = 0;
            float oldestAt = float.MaxValue;
            for (int i = 0; i < _pool.Length; i++)
            {
                // A paused gameplay voice reports isPlaying ==
                // false; do not steal it for a UI tick.
                bool heldForPause = _paused
                    && _poolNames[i] != null
                    && !_poolNames[i].StartsWith("ui_")
                    && _pool[i].clip != null
                    && _pool[i].time > 0f;
                if (!_pool[i].isPlaying && !heldForPause)
                {
                    _poolStartedAt[i] = now;
                    return i;
                }
                if (_poolStartedAt[i] < oldestAt)
                {
                    oldestAt = _poolStartedAt[i];
                    oldest = i;
                }
            }
            _poolStartedAt[oldest] = now;
            return oldest;
        }

        private static float MinRetriggerInterval(string name)
        {
            // Stops identical one-shots stacking into a loud comb
            // when a timer or trigger fires in bursts.
            switch (name)
            {
                case "ui_hover": return 0.07f;
                case "ui_click": return 0.04f;
                case "crackle": return 0.06f;
                case "step": return 0.09f;
                case "step_metal": return 0.09f;
                case "clank": return 0.04f;
                case "drip": return 0.25f;
                default: return 0f;
            }
        }

        private static int PriorityFor(string name)
        {
            // Unity priority: 0 is most important, 256 least.
            if (name.StartsWith("ui_")) return 64;
            switch (name)
            {
                case "alarm":
                case "objective":
                case "win":
                case "hit":
                    return 80;
                case "drip":
                case "crackle":
                case "machinery":
                    return 180;
                default:
                    return 128;
            }
        }

        // ---------------------------------------------------------- synth

        private AudioClip MakeClip(string name, float[] samples,
            float targetPeak, bool loop = false)
        {
            int n = samples.Length;
            // Remove DC offset (finite low-passed noise has a
            // nonzero mean, which thumps on loop points).
            double mean = 0.0;
            for (int i = 0; i < n; i++) mean += samples[i];
            mean /= Mathf.Max(1, n);
            float peak = 0f;
            for (int i = 0; i < n; i++)
            {
                samples[i] = SoftClip(samples[i] - (float)mean);
                float a = Mathf.Abs(samples[i]);
                if (a > peak) peak = a;
            }
            if (peak > 0.0001f)
            {
                float gain = Mathf.Clamp(targetPeak, 0.01f, 0.95f) / peak;
                for (int i = 0; i < n; i++) samples[i] *= gain;
            }
            if (!loop && n > 256)
            {
                // 1 ms fade-in and 6 ms fade-out kill start/end
                // clicks without blunting transients.
                int fadeIn = 24;
                int fadeOut = 132;
                for (int i = 0; i < fadeIn; i++)
                    samples[i] *= (float)i / fadeIn;
                for (int i = 0; i < fadeOut; i++)
                    samples[n - 1 - i] *= (float)i / fadeOut;
            }
            var clip = AudioClip.Create(name, n, 1, SampleRate, false);
            clip.SetData(samples, 0);
            _clips[name] = clip;
            return clip;
        }

        private static float SoftClip(float x)
        {
            // Linear below the knee, tanh-compressed above it,
            // asymptote at 1. Replaces the old per-sample hard
            // clamp in Mix, which flat-topped loud mixes.
            const float knee = 0.75f;
            float a = Mathf.Abs(x);
            if (a <= knee) return x;
            float over = (a - knee) / (1f - knee);
            float shaped = knee + (1f - knee)
                * (float)System.Math.Tanh(over);
            return x < 0f ? -shaped : shaped;
        }

        private static float[] Buffer(float duration)
        {
            return new float[Mathf.Max(1, (int)(duration * SampleRate))];
        }

        private static void AddAt(float[] dst, float[] src,
            float offsetSeconds, float gain)
        {
            int offset = (int)(offsetSeconds * SampleRate);
            for (int i = 0; i < src.Length && offset + i < dst.Length; i++)
            {
                if (offset + i >= 0) dst[offset + i] += src[i] * gain;
            }
        }

        private float[] Tone(float freq, float duration, float volume,
            float slideTo = 0f, float harmonicGain = 0f)
        {
            int n = (int)(duration * SampleRate);
            var s = new float[n];
            float phase = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / n;
                float f = slideTo > 0f ? Mathf.Lerp(freq, slideTo, t) : freq;
                phase += 2f * Mathf.PI * f / SampleRate;
                // Fast attack, decaying sustain, short release.
                // The old sine swell made every tone sound like a
                // slow "woo" and buried the attack.
                float attack = Mathf.Min(1f, i / (0.006f * SampleRate));
                float release = Mathf.Min(1f, (1f - t) / 0.12f);
                float env = attack * release
                    * (0.35f + 0.65f * Mathf.Exp(-3f * t));
                float wave = Mathf.Sin(phase);
                if (harmonicGain > 0f)
                    wave += Mathf.Sin(phase * 2f) * harmonicGain;
                s[i] = wave * volume * env;
            }
            return s;
        }

        private float[] Noise(float duration, float volume, float smooth,
            bool loopable = false)
        {
            int n = (int)(duration * SampleRate);
            int fade = loopable ? n / 4 : 0;
            var raw = new float[n + fade];
            float state = 0f;
            // One-pole low-pass throws away most of the energy at
            // high smoothing (the old forge loop and machinery
            // were far quieter than their nominal volume). This
            // compensation keeps "volume" meaning roughly the same
            // RMS at any smoothing; MakeClip caps the peak.
            float alpha = 1f - smooth;
            float compensation = Mathf.Min(3.2f,
                1f / Mathf.Sqrt(alpha / (2f - alpha)));
            for (int i = 0; i < raw.Length; i++)
            {
                float white = (float)(_rng.NextDouble() * 2.0 - 1.0);
                state = Mathf.Lerp(white, state, smooth);
                float env = loopable ? 1f
                    : Mathf.Sin(Mathf.PI
                        * Mathf.Min(1f, (float)i / n * 1.05f));
                raw[i] = state * volume * compensation * env;
            }
            if (!loopable) return raw;
            // Seamless loop: blend the head with the samples that
            // would have followed the tail, so the wrap point is
            // continuous. The old code blended with tail samples
            // from a quarter-loop earlier, which still clicked.
            var s = new float[n];
            System.Array.Copy(raw, s, n);
            for (int i = 0; i < fade; i++)
            {
                float w = (float)(i + 1) / (fade + 1);
                s[i] = Mathf.Lerp(raw[n + i], raw[i], w);
            }
            return s;
        }

        private float[] BrightNoise(float duration, float volume)
        {
            // High-passed noise (white minus its low-pass): the
            // sizzle layer for welding and scrapes.
            int n = (int)(duration * SampleRate);
            var s = new float[n];
            float state = 0f;
            for (int i = 0; i < n; i++)
            {
                float white = (float)(_rng.NextDouble() * 2.0 - 1.0);
                state = Mathf.Lerp(white, state, 0.72f);
                s[i] = (white - state) * volume;
            }
            return s;
        }

        private float[] Burst(float[] samples, float decay)
        {
            // Exponential decay envelope for raw noise layers, so
            // they do not start and stop at full level.
            for (int i = 0; i < samples.Length; i++)
            {
                float t = (float)i / SampleRate;
                float attack = Mathf.Min(1f, i / (0.004f * SampleRate));
                samples[i] *= attack * Mathf.Exp(-decay * t);
            }
            return samples;
        }

        private float[] DoorSound()
        {
            float[] buf = Buffer(1.0f);
            AddAt(buf, Noise(0.95f, 0.55f, 0.65f), 0f, 1f);
            AddAt(buf, Burst(BrightNoise(0.7f, 0.12f), 2.5f), 0f, 1f);
            AddAt(buf, Clank(0.5f, 0.6f), 0.55f, 0.8f);
            return buf;
        }

        private float[] Mix(params float[][] parts)
        {
            int len = 0;
            foreach (float[] p in parts) len = Mathf.Max(len, p.Length);
            var s = new float[len];
            foreach (float[] p in parts)
            {
                for (int i = 0; i < p.Length; i++) s[i] += p[i];
            }
            return s;
        }

        private void AddPops(float[] dst, int count, float amp,
            float fromSeconds, float toSeconds, float decay)
        {
            // Short decaying noise bursts: forge spatter, weld
            // crackle, rock ticks. Keep loop pops away from the
            // edges so the loop point stays seamless.
            int from = (int)(fromSeconds * SampleRate);
            int span = Mathf.Max(1,
                (int)((toSeconds - fromSeconds) * SampleRate));
            int popLength = (int)(0.045f * SampleRate);
            for (int p = 0; p < count; p++)
            {
                int start = from + (int)(_rng.NextDouble() * span);
                float popAmp = amp
                    * (0.35f + (float)_rng.NextDouble() * 0.65f);
                float state = 0f;
                for (int i = 0; i < popLength
                    && start + i < dst.Length; i++)
                {
                    float white = (float)(_rng.NextDouble() * 2.0 - 1.0);
                    state = Mathf.Lerp(white, state, 0.45f);
                    float t = (float)i / SampleRate;
                    dst[start + i] += state * popAmp
                        * Mathf.Exp(-decay * t);
                }
            }
        }

        private float[] Clank(float duration = 0.45f, float freqScale = 1f)
        {
            // Inharmonic metal partials with fast decay, plus a
            // low body partial and a short strike transient so it
            // reads as metal on small speakers too.
            float[] partials = { 196f, 523f, 1244f, 1875f, 2637f, 3520f };
            float[] gains = { 0.30f, 0.50f, 0.34f, 0.26f, 0.16f, 0.09f };
            int n = (int)(duration * SampleRate);
            var s = new float[n];
            for (int p = 0; p < partials.Length; p++)
            {
                float decay = 6f + p * 5f;
                float freq = partials[p] * freqScale;
                for (int i = 0; i < n; i++)
                {
                    float t = (float)i / SampleRate;
                    s[i] += Mathf.Sin(2f * Mathf.PI * freq * t)
                        * gains[p] * Mathf.Exp(-decay * t);
                }
            }
            int transient = (int)(0.008f * SampleRate);
            float state = 0f;
            for (int i = 0; i < transient && i < n; i++)
            {
                float white = (float)(_rng.NextDouble() * 2.0 - 1.0);
                state = Mathf.Lerp(white, state, 0.3f);
                s[i] += state * 0.55f
                    * (1f - (float)i / transient);
            }
            return s;
        }

        private float[] Thud(float duration, float freq, float volume)
        {
            int n = (int)(duration * SampleRate);
            var s = new float[n];
            float phase = 0f;
            float state = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / SampleRate;
                float f = Mathf.Lerp(freq, freq * 0.55f,
                    (float)i / n);
                phase += 2f * Mathf.PI * f / SampleRate;
                float white = (float)(_rng.NextDouble() * 2.0 - 1.0);
                state = Mathf.Lerp(white, state, 0.82f);
                float env = Mathf.Exp(-16f * t);
                s[i] = (Mathf.Sin(phase) * 0.8f + state * 1.6f)
                    * volume * env;
            }
            return s;
        }

        private float[] Drip()
        {
            // Pitch falls fast then settles, like a real droplet
            // "plink"; echoes are quieter and lower, not copies.
            float[] buf = Buffer(1.1f);
            AddAt(buf, DripPing(1350f, 0.5f), 0f, 1f);
            AddAt(buf, DripPing(1050f, 0.38f), 0.31f, 0.34f);
            AddAt(buf, DripPing(820f, 0.3f), 0.62f, 0.15f);
            return buf;
        }

        private float[] DripPing(float startFreq, float volume)
        {
            int n = (int)(0.28f * SampleRate);
            var s = new float[n];
            float phase = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / SampleRate;
                float f = startFreq * (0.38f + 0.62f
                    * Mathf.Exp(-22f * t));
                phase += 2f * Mathf.PI * f / SampleRate;
                float env = Mathf.Min(1f, i / (0.003f * SampleRate))
                    * Mathf.Exp(-11f * t);
                s[i] = Mathf.Sin(phase) * volume * env;
            }
            return s;
        }

        private float[] Alarm()
        {
            int n = (int)(0.8f * SampleRate);
            var s = new float[n];
            float phase = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / SampleRate;
                float f = (t % 0.4f) < 0.2f ? 740f : 554f;
                // Integrate phase so the frequency switch does
                // not click (the old sin(2*pi*f*t) jumped phase).
                phase += 2f * Mathf.PI * f / SampleRate;
                float env = Mathf.Min(1f, t * 12f)
                    * Mathf.Min(1f, (0.8f - t) * 8f);
                s[i] = (Mathf.Sin(phase)
                    + Mathf.Sin(phase * 2f) * 0.25f) * 0.32f * env;
            }
            return s;
        }

        private float[] Hum()
        {
            // 2 s loop; 60/120/180/240/360 Hz and the 0.5 Hz
            // amplitude wobble all complete integer cycles, so it
            // loops cleanly. The extra harmonics and faint motor
            // noise give it presence on laptop / Ally speakers,
            // where a near-pure 60 Hz tone is inaudible.
            int n = (int)(2.0f * SampleRate);
            var s = new float[n];
            float[] noise = Noise(2.0f, 0.05f, 0.9f, true);
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / SampleRate;
                float wobble = 0.92f + 0.08f
                    * Mathf.Sin(2f * Mathf.PI * 0.5f * t);
                s[i] = (Mathf.Sin(2f * Mathf.PI * 60f * t) * 0.42f
                    + Mathf.Sin(2f * Mathf.PI * 120f * t) * 0.30f
                    + Mathf.Sin(2f * Mathf.PI * 180f * t) * 0.16f
                    + Mathf.Sin(2f * Mathf.PI * 240f * t) * 0.10f
                    + Mathf.Sin(2f * Mathf.PI * 360f * t) * 0.05f)
                    * wobble + noise[i];
            }
            return s;
        }

        private float[] CaveLoop()
        {
            // 6 s bed: deep air noise with a slow swell (one cycle
            // per loop, so it stays seamless), a faint high layer,
            // and sparse rock ticks away from the edges.
            float[] low = Noise(6.0f, 0.5f, 0.94f, true);
            float[] air = Noise(6.0f, 0.07f, 0.55f, true);
            var s = new float[low.Length];
            for (int i = 0; i < s.Length; i++)
            {
                float t = (float)i / SampleRate;
                float swell = 0.78f + 0.22f * Mathf.Sin(
                    2f * Mathf.PI * t / 6.0f - Mathf.PI * 0.5f);
                s[i] = low[i] * swell + air[i];
            }
            AddPops(s, 7, 0.16f, 0.6f, 5.4f, 70f);
            return s;
        }

        private float[] ForgeLoop()
        {
            // 4 s loop: rumble plus mid crackle bed plus spatter
            // pops (kept away from the edges for a clean wrap).
            float[] low = Noise(4.0f, 0.55f, 0.82f, true);
            float[] mid = Noise(4.0f, 0.16f, 0.4f, true);
            var s = Mix(low, mid);
            AddPops(s, 30, 0.5f, 0.4f, 3.6f, 55f);
            return s;
        }

        private float[] Weld()
        {
            // 3 s to match the build FX duration. Bright sizzle
            // gated in random bursts (arc strikes and sputters),
            // spatter pops, faint mains buzz and arc whine,
            // fading out over the last 0.6 s. The old clip was
            // 0.85 s of steady white hiss.
            float[] buf = Buffer(3.0f);
            float[] sizzle = BrightNoise(3.0f, 0.5f);
            float[] body = Noise(3.0f, 0.22f, 0.35f);
            float gate = 0.6f;
            float gateTarget = 1f;
            int gateCountdown = 0;
            float phase = 0f;
            for (int i = 0; i < buf.Length; i++)
            {
                float t = (float)i / SampleRate;
                if (--gateCountdown <= 0)
                {
                    gateCountdown = (int)((0.03f
                        + (float)_rng.NextDouble() * 0.07f) * SampleRate);
                    gateTarget = _rng.NextDouble() < 0.22
                        ? 0.12f
                        : 0.55f + (float)_rng.NextDouble() * 0.65f;
                }
                gate = Mathf.Lerp(gate, gateTarget, 0.004f);
                float env = Mathf.Min(1f, t / 0.03f)
                    * Mathf.Min(1f, (3.0f - t) / 0.6f);
                phase += 2f * Mathf.PI
                    * Mathf.Lerp(3200f, 2100f, t / 3.0f) / SampleRate;
                float buzz = Mathf.Sin(2f * Mathf.PI * 100f * t) * 0.035f;
                float whine = Mathf.Sin(phase) * 0.018f;
                buf[i] = (sizzle[i] * gate + body[i] * 0.7f
                    + buzz + whine) * env;
            }
            AddPops(buf, 110, 0.55f, 0.05f, 2.7f, 80f);
            return buf;
        }

        private float[] Machinery()
        {
            // Distant plant: deep rumble, mains hum, one muffled
            // clunk partway through, slow attack and release so
            // it drifts in and out of the ambience.
            float[] buf = Buffer(2.4f);
            float[] rumble = Noise(2.4f, 0.5f, 0.93f);
            for (int i = 0; i < buf.Length; i++)
            {
                float t = (float)i / SampleRate;
                float env = Mathf.Min(1f, t / 0.45f)
                    * Mathf.Min(1f, (2.4f - t) / 0.7f);
                float hum = Mathf.Sin(2f * Mathf.PI * 55f * t) * 0.16f
                    + Mathf.Sin(2f * Mathf.PI * 110f * t) * 0.09f;
                buf[i] = (rumble[i] + hum) * env;
            }
            AddAt(buf, Clank(0.5f, 0.55f), 1.15f, 0.22f);
            return buf;
        }

        private float[] BuildSound()
        {
            // Three staggered clanks over a rising tone with a
            // weld-sizzle layer: parts being hammered together,
            // not one tone plus one clank.
            float[] buf = Buffer(1.05f);
            AddAt(buf, Clank(0.45f, 1f), 0f, 0.85f);
            AddAt(buf, Clank(0.45f, 0.88f), 0.24f, 0.7f);
            AddAt(buf, Clank(0.5f, 1.12f), 0.48f, 0.8f);
            AddAt(buf, Tone(220f, 0.85f, 0.3f, 440f, 0.25f), 0f, 1f);
            float[] sizzle = BrightNoise(0.8f, 0.1f);
            for (int i = 0; i < sizzle.Length; i++)
            {
                float t = (float)i / sizzle.Length;
                sizzle[i] *= Mathf.Sin(Mathf.PI * t);
            }
            AddAt(buf, sizzle, 0.05f, 1f);
            AddAt(buf, Tone(880f, 0.4f, 0.14f, 0f, 0.3f), 0.58f, 1f);
            return buf;
        }

        private float[] EquipSound()
        {
            // Servo whir (amplitude-modulated rising tone) ending
            // in a heavy clank as the suit locks on.
            float[] buf = Buffer(0.85f);
            int servoLength = (int)(0.55f * SampleRate);
            float phase = 0f;
            for (int i = 0; i < servoLength; i++)
            {
                float t = (float)i / servoLength;
                float f = Mathf.Lerp(280f, 920f, t);
                phase += 2f * Mathf.PI * f / SampleRate;
                float am = 0.65f + 0.35f
                    * Mathf.Sin(2f * Mathf.PI * 34f * i / SampleRate);
                float env = Mathf.Sin(Mathf.PI * Mathf.Min(1f, t * 1.08f));
                buf[i] += Mathf.Sin(phase) * 0.26f * am * env;
            }
            AddAt(buf, Clank(0.5f, 0.8f), 0.42f, 0.9f);
            AddAt(buf, Tone(180f, 0.5f, 0.3f, 520f), 0.05f, 1f);
            return buf;
        }

        private float[] ObjectiveSting()
        {
            // Two rising notes with a soft metal tick. The 0.3 s
            // of lead-in silence lets a build clank finish first.
            float[] buf = Buffer(1.15f);
            AddAt(buf, Clank(0.35f, 1.3f), 0.3f, 0.14f);
            AddAt(buf, Tone(659f, 0.6f, 0.42f, 0f, 0.3f), 0.3f, 1f);
            AddAt(buf, Tone(988f, 0.65f, 0.4f, 0f, 0.3f), 0.5f, 1f);
            return buf;
        }

        private float[] UiClick()
        {
            float[] buf = Buffer(0.08f);
            float[] tick = BrightNoise(0.03f, 0.5f);
            for (int i = 0; i < tick.Length; i++)
                tick[i] *= Mathf.Exp(-90f * i / SampleRate);
            AddAt(buf, tick, 0f, 1f);
            AddAt(buf, Tone(1560f, 0.07f, 0.32f, 1180f, 0.2f), 0f, 1f);
            return buf;
        }

        private float[] UiHover()
        {
            return Tone(1175f, 0.055f, 0.3f, 1318f, 0.15f);
        }

        private float[] Denied()
        {
            // Low buzz for "not enough parts" bench hints.
            float[] buf = Buffer(0.24f);
            float phase = 0f;
            for (int i = 0; i < buf.Length; i++)
            {
                float t = (float)i / buf.Length;
                float f = Mathf.Lerp(185f, 138f, t);
                phase += 2f * Mathf.PI * f / SampleRate;
                float env = Mathf.Min(1f, i / (0.008f * SampleRate))
                    * Mathf.Min(1f, (1f - t) / 0.25f);
                buf[i] = (Mathf.Sin(phase)
                    + Mathf.Sin(phase * 3f) * 0.33f
                    + Mathf.Sin(phase * 5f) * 0.14f) * 0.34f * env;
            }
            return buf;
        }

        private float[] Crackle()
        {
            // A small cluster of spatter pops instead of one
            // flat noise burst.
            float[] buf = Buffer(0.22f);
            AddPops(buf, 8, 0.8f, 0f, 0.16f, 60f);
            AddAt(buf, Noise(0.18f, 0.12f, 0.5f), 0f, 1f);
            return buf;
        }

        private float[] StepMetal()
        {
            float[] buf = Buffer(0.3f);
            AddAt(buf, Thud(0.16f, 82f, 0.55f), 0f, 1f);
            AddAt(buf, Clank(0.28f, 1.25f), 0f, 0.55f);
            return buf;
        }

        private float[] WinSting()
        {
            // Arpeggiated chord instead of four tones starting at
            // once (which summed past full scale and hard-clipped).
            float[] buf = Buffer(1.3f);
            AddAt(buf, Tone(523f, 0.95f, 0.4f, 0f, 0.25f), 0f, 1f);
            AddAt(buf, Tone(659f, 0.9f, 0.34f, 0f, 0.25f), 0.13f, 1f);
            AddAt(buf, Tone(784f, 0.85f, 0.34f, 0f, 0.25f), 0.26f, 1f);
            AddAt(buf, Tone(1046f, 0.8f, 0.3f, 0f, 0.3f), 0.39f, 1f);
            return buf;
        }

        private float[] RingBell()
        {
            float[] buf = Buffer(0.8f);
            AddAt(buf, Tone(1046f, 0.75f, 0.42f, 0f, 0.35f), 0f, 1f);
            AddAt(buf, Tone(1568f, 0.55f, 0.2f), 0.02f, 1f);
            AddAt(buf, Tone(2093f, 0.35f, 0.1f), 0.04f, 1f);
            return buf;
        }

        private void BuildClips()
        {
            // Target peaks are the balance sheet: loud events near
            // 0.85, feedback near 0.55, ambience one-shots near
            // 0.5, UI quiet. Call-site dB offsets still apply on
            // top of these.
            MakeClip("pickup",
                Tone(880f, 0.2f, 0.5f, 1320f, 0.3f), 0.55f);
            MakeClip("build", BuildSound(), 0.86f);
            MakeClip("clank", Clank(), 0.8f);
            MakeClip("equip", EquipSound(), 0.84f);
            MakeClip("step", Thud(0.16f, 74f, 0.6f), 0.45f);
            MakeClip("step_metal", StepMetal(), 0.58f);
            MakeClip("hit", Mix(Tone(140f, 0.22f, 0.6f, 65f),
                Thud(0.18f, 90f, 0.5f)), 0.85f);
            MakeClip("flame", Mix(Noise(0.38f, 0.5f, 0.4f),
                Burst(BrightNoise(0.38f, 0.16f), 4f)), 0.68f);
            MakeClip("repulsor", Mix(
                Tone(1500f, 0.3f, 0.5f, 280f, 0.2f),
                Burst(BrightNoise(0.14f, 0.22f), 14f),
                Thud(0.2f, 95f, 0.35f)), 0.74f);
            MakeClip("thruster", Mix(Noise(0.8f, 0.5f, 0.5f),
                Tone(92f, 0.8f, 0.34f, 54f)), 0.8f);
            MakeClip("turret", Mix(Tone(980f, 0.14f, 0.45f, 240f),
                Burst(BrightNoise(0.05f, 0.25f), 30f)), 0.58f);
            MakeClip("door", DoorSound(), 0.88f);
            MakeClip("alarm", Alarm(), 0.52f);
            MakeClip("drip", Drip(), 0.5f);
            MakeClip("crackle", Crackle(), 0.42f);
            MakeClip("ring", RingBell(), 0.52f);
            MakeClip("win", WinSting(), 0.85f);
            MakeClip("weld", Weld(), 0.68f);
            MakeClip("machinery", Machinery(), 0.55f);
            MakeClip("objective", ObjectiveSting(), 0.68f);
            MakeClip("ui_click", UiClick(), 0.5f);
            MakeClip("ui_hover", UiHover(), 0.26f);
            MakeClip("denied", Denied(), 0.5f);
            MakeClip("forge_loop", ForgeLoop(), 0.62f, true);
            MakeClip("hum_loop", Hum(), 0.55f, true);
            MakeClip("cave_loop", CaveLoop(), 0.5f, true);
        }
    }
}
