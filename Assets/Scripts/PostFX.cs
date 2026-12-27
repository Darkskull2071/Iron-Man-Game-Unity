using System.Collections.Generic;
using UnityEngine;

namespace IronManGame
{
    /// <summary>
    /// Bloom + color grading (v0.1.7), built-in RP with no
    /// post-processing package: a custom shader
    /// (Resources/Shaders/PostFX) driven from OnRenderImage.
    ///
    /// Pipeline: soft-knee prefilter at half res -> 13-tap
    /// downsample chain -> additive tent upsample back up (every
    /// scale contributes) -> composite with ACES filmic tonemap,
    /// saturation/contrast, vignette and a light FXAA (MSAA
    /// cannot be relied on once an image effect owns the camera
    /// target).
    ///
    /// v0.1.11: REAL god rays — screen-space volumetric light
    /// scattering (GPU Gems radial blur toward the sun's screen
    /// position, bright-pass occlusion mask from the HDR scene)
    /// so rays emanate from the actual sun disc through the
    /// cave crack and are occluded by real rock edges, instead
    /// of the fake additive cone alone. DayNight.cs feeds
    /// SunDirection/SunTint/SunVisibility every frame.
    ///
    /// v0.1.14: camera motion blur, velocity-less. The yaw/pitch
    /// delta since last frame becomes a screen-space blur vector
    /// and the composite pass (3) averages a few taps along it
    /// instead of the single sample + FXAA. No history buffer,
    /// so no ghosting, no accumulation RT to resize or clear,
    /// and nothing to smear across title -> game or a pause.
    /// F2-gated via Levels (ApplyQuality sets 3 / 4 / 5): off on
    /// Low, subtle on Medium, slightly stronger on High. Only
    /// camera rotation blurs; translation and moving objects do
    /// not, which keeps it cheap and predictable at 60fps.
    ///
    /// The Canvas is ScreenSpaceOverlay, so HUD/menus/title text
    /// render after this and stay crisp; only the 3D scene (and
    /// the cave behind the title) is graded.
    ///
    /// If the shader fails to load, this component disables
    /// itself and the game runs ungraded — never a black screen.
    /// </summary>
    public class PostFX : MonoBehaviour
    {
        // v0.1.11 balance pass: threshold 0.80 -> 0.95 and
        // intensity down, so only true highlights (sun disc,
        // reactor, flame cores) bloom instead of every lamp
        // blowing out against a near-black cave.
        public float Threshold = 0.95f;
        public float SoftKnee = 0.55f;
        public float BloomIntensity = 0.45f;
        // v0.1.9: 1.10 -> 1.25; v0.1.10: -> 1.35; v0.1.11:
        // -> 1.28, slightly down because the ambient/sconce
        // lift does the cave work now and the shaft/sun patch
        // must not double-lift into blowout.
        public float Exposure = 1.28f;
        public float Saturation = 1.08f;
        public float Contrast = 1.05f;
        public float Vignette = 0.28f;
        public int Levels = 4;        // F2 tier sets 3 / 4 / 5
        public bool Fxaa = true;

        // Camera motion blur (v0.1.14). Toggle plus a strength
        // multiplier for tuning; the F2 tier still gates it
        // (off Low / subtle Medium / stronger High, keyed off
        // Levels so no other file has to wire it up).
        public bool MotionBlur = true;
        public float MotionBlurStrength = 1f;

        // God rays (v0.1.11), driven by DayNight.cs.
        public Vector3 SunDirection =
            new Vector3(-0.355f, 0.743f, 0.567f);
        public Color SunTint = new Color(1f, 0.93f, 0.78f);
        public float SunVisibility = 1f; // elevation fade 0..1
        public int ShaftSamples = 48;    // F2: 24 / 48 / 64

        private Material _material;
        private Camera _camera;
        private bool _failed;

        // Motion-blur state: last frame's camera orientation and
        // position, plus the Levels value seen then (a change
        // means F2 was pressed, so drop the baseline).
        private Vector3 _prevForward;
        private Vector3 _prevPosition;
        private bool _hasPrevFrame;
        private int _prevLevels = -1;

        private void Awake()
        {
            Shader shader = Resources.Load<Shader>("Shaders/PostFX");
            if (shader == null || !shader.isSupported)
            {
                _failed = true;
                enabled = false;
                return;
            }
            _material = new Material(shader);
            _material.hideFlags = HideFlags.HideAndDontSave;

            Camera cam = GetComponent<Camera>();
            _camera = cam;
            if (cam != null)
            {
                // HDR target so emissive values above 1 survive
                // to the prefilter instead of clipping at white.
                cam.allowHDR = true;
                cam.allowMSAA = true;
            }
        }

        private void OnEnable()
        {
            // Fresh baseline after (re)enable: the first frame
            // back must not blur against a stale orientation.
            _hasPrevFrame = false;
        }

        private void OnDestroy()
        {
            if (_material != null) DestroyImmediate(_material);
        }

        private RenderTexture Temp(int w, int h)
        {
            RenderTexture rt = RenderTexture.GetTemporary(
                w, h, 0, RenderTextureFormat.ARGBHalf,
                RenderTextureReadWrite.Linear);
            rt.filterMode = FilterMode.Bilinear;
            rt.wrapMode = TextureWrapMode.Clamp;
            return rt;
        }

        private void SetTexelSize(RenderTexture src)
        {
            _material.SetVector("_TexelSize", new Vector4(
                1f / src.width, 1f / src.height,
                src.width, src.height));
        }

        // Motion-blur vector for this frame, packed for the
        // shader: xy = blur length in UV, z = tap count
        // (0 = off, composite takes its normal path).
        // Called exactly once per rendered frame; it always
        // refreshes the baseline, even when blur is off, paused
        // or on Low, so re-enabling never sees a stale delta.
        private Vector4 MotionBlurParams(RenderTexture src)
        {
            if (_camera == null) return Vector4.zero;

            // F2 quality change: clear the baseline so the
            // switch frame itself never blurs.
            if (Levels != _prevLevels)
            {
                _prevLevels = Levels;
                _hasPrevFrame = false;
            }

            Transform camT = _camera.transform;
            Vector3 forward = camT.forward;
            Vector3 position = camT.position;
            bool hadPrev = _hasPrevFrame;
            Vector3 prevForward = _prevForward;
            Vector3 prevPosition = _prevPosition;
            _prevForward = forward;
            _prevPosition = position;
            _hasPrevFrame = true;

            // Off on Low (Levels 3); Medium 4, High 5.
            if (!MotionBlur || Levels < 4 || !hadPrev)
                return Vector4.zero;

            // Pause, hitch, alt-tab or first frame after a
            // stall: a long gap is not camera motion.
            float dt = Time.unscaledDeltaTime;
            if (Time.timeScale <= 0f || dt <= 0f || dt > 0.1f)
                return Vector4.zero;

            // Teleport / title -> game spawn snap: real play
            // (even flight) moves far less than 2m per frame.
            if (Vector3.Distance(position, prevPosition) > 2f)
                return Vector4.zero;

            // Yaw from the flattened forwards, pitch from the
            // elevation angle. Roll is ignored on purpose.
            Vector3 prevFlat = new Vector3(
                prevForward.x, 0f, prevForward.z);
            Vector3 flat = new Vector3(forward.x, 0f, forward.z);
            if (prevFlat.sqrMagnitude < 0.0001f
                || flat.sqrMagnitude < 0.0001f)
                return Vector4.zero; // looking straight up/down
            float yawDelta = Vector3.SignedAngle(
                prevFlat, flat, Vector3.up);
            float pitchDelta =
                (Mathf.Asin(Mathf.Clamp(forward.y, -1f, 1f))
                - Mathf.Asin(Mathf.Clamp(prevForward.y, -1f, 1f)))
                * Mathf.Rad2Deg;
            float angle = Mathf.Sqrt(
                yawDelta * yawDelta + pitchDelta * pitchDelta);

            // Deadzone keeps slow pans and a still camera
            // perfectly crisp (and on the FXAA path). A huge
            // one-frame swing is a snap, not a flick: at 60fps
            // 25 degrees/frame is 1500 degrees/second.
            if (angle < 0.15f || angle > 25f)
                return Vector4.zero;

            bool high = Levels >= 5;
            // Shutter fraction of the frame's rotation, and
            // tap count. Medium: 0.35 / 6 taps, capped at
            // 1.2% of screen width (~23px at 1920). High:
            // 0.55 / 10 taps, capped at 2.0% (~38px).
            float shutter = (high ? 0.55f : 0.35f)
                * Mathf.Clamp(MotionBlurStrength, 0f, 2f);
            if (shutter <= 0.001f) return Vector4.zero;
            int taps = high ? 10 : 6;
            float maxLength = high ? 0.020f : 0.012f;

            // Degrees -> UV via the actual FOV, so the blur
            // length tracks how far the image really moved.
            float vFov = Mathf.Max(1f, _camera.fieldOfView);
            float aspect = (float)src.width
                / Mathf.Max(1, src.height);
            float hFov = 2f * Mathf.Atan(
                Mathf.Tan(vFov * 0.5f * Mathf.Deg2Rad) * aspect)
                * Mathf.Rad2Deg;
            Vector2 blur = new Vector2(
                -yawDelta / hFov, -pitchDelta / vFov) * shutter;
            if (blur.magnitude > maxLength)
                blur = blur.normalized * maxLength;
            return new Vector4(blur.x, blur.y, taps, 0f);
        }

        private void OnRenderImage(RenderTexture src,
            RenderTexture dest)
        {
            if (_failed || _material == null)
            {
                Graphics.Blit(src, dest);
                return;
            }

            int w = Mathf.Max(2, src.width / 2);
            int h = Mathf.Max(2, src.height / 2);

            // Prefilter (pass 0) into the first half-res level.
            float knee = Threshold * SoftKnee;
            _material.SetVector("_ThresholdParams", new Vector4(
                Threshold, Threshold - knee, 2f * knee,
                0.25f / Mathf.Max(knee, 0.0001f)));
            SetTexelSize(src);

            var chain = new List<RenderTexture>();
            RenderTexture level = Temp(w, h);
            Graphics.Blit(src, level, _material, 0);
            chain.Add(level);

            // Downsample chain (pass 1).
            while (chain.Count < Levels && w > 8 && h > 8)
            {
                w = Mathf.Max(2, w / 2);
                h = Mathf.Max(2, h / 2);
                RenderTexture next = Temp(w, h);
                SetTexelSize(chain[chain.Count - 1]);
                Graphics.Blit(chain[chain.Count - 1], next,
                    _material, 1);
                chain.Add(next);
            }

            // Additive tent upsample (pass 2) back up the chain,
            // so wide soft glow and tight core both contribute.
            _material.SetFloat("_SampleScale", 1f);
            for (int i = chain.Count - 1; i > 0; i--)
            {
                SetTexelSize(chain[i]);
                Graphics.Blit(chain[i], chain[i - 1], _material, 2);
            }

            // God rays (pass 4) at half res: radial blur of the
            // bright-pass occlusion mask toward the sun's screen
            // position. Skipped entirely when the sun is behind
            // the camera, far off-screen, or below the horizon
            // (SunVisibility from DayNight).
            RenderTexture shaft = null;
            float shaftIntensity = 0f;
            if (_camera != null && SunVisibility > 0.001f)
            {
                Vector3 sunDir = SunDirection.normalized;
                float facing = Vector3.Dot(
                    _camera.transform.forward, sunDir);
                Vector3 vp = _camera.WorldToViewportPoint(
                    _camera.transform.position + sunDir * 100f);
                if (vp.z > 0f && facing > -0.25f)
                {
                    // Fade as the sun leaves the frame so rays
                    // don't pop when it crosses the edge.
                    float edge = Mathf.Max(
                        Mathf.Abs(vp.x - 0.5f),
                        Mathf.Abs(vp.y - 0.5f));
                    float edgeFade = 1f - Mathf.Clamp01(
                        (edge - 0.65f) / 0.55f);
                    shaftIntensity = SunVisibility * edgeFade
                        * Mathf.Clamp01((facing + 0.25f) / 0.6f);
                    if (shaftIntensity > 0.001f)
                    {
                        shaft = Temp(Mathf.Max(2, src.width / 2),
                            Mathf.Max(2, src.height / 2));
                        _material.SetVector("_SunScreenPos",
                            new Vector4(vp.x, vp.y, 0f, 0f));
                        _material.SetColor("_SunColor", SunTint);
                        // x samples, y density, z decay,
                        // w exposure (modest: added pre-ACES).
                        // v0.1.13: shorter, softer rays.
                        _material.SetVector("_ShaftParams",
                            new Vector4(ShaftSamples, 0.82f,
                                0.955f, 0.42f));
                        SetTexelSize(src);
                        Graphics.Blit(src, shaft, _material, 4);
                    }
                    else shaftIntensity = 0f;
                }
            }

            // Composite + grade (pass 3): scene + bloom + god
            // rays, all pre-ACES so highlights roll off.
            _material.SetTexture("_BloomTex", chain[0]);
            _material.SetTexture("_ShaftTex",
                shaft != null ? shaft : chain[0]);
            _material.SetFloat("_ShaftIntensity",
                shaftIntensity);
            _material.SetFloat("_BloomIntensity", BloomIntensity);
            _material.SetFloat("_Exposure", Exposure);
            _material.SetFloat("_Saturation", Saturation);
            _material.SetFloat("_Contrast", Contrast);
            _material.SetFloat("_Vignette", Vignette);
            _material.SetFloat("_IsLinear",
                QualitySettings.activeColorSpace
                    == ColorSpace.Linear ? 1f : 0f);
            _material.SetFloat("_Fxaa", Fxaa ? 1f : 0f);
            // Motion blur rides the composite pass: xy = UV
            // blur vector, z = taps (0 = off this frame).
            _material.SetVector("_MotionParams",
                MotionBlurParams(src));
            SetTexelSize(src);
            Graphics.Blit(src, dest, _material, 3);

            for (int i = 0; i < chain.Count; i++)
                RenderTexture.ReleaseTemporary(chain[i]);
            if (shaft != null)
                RenderTexture.ReleaseTemporary(shaft);
        }
    }
}
