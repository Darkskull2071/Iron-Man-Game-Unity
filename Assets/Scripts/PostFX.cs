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
    /// The Canvas is ScreenSpaceOverlay, so HUD/menus/title text
    /// render after this and stay crisp; only the 3D scene (and
    /// the cave behind the title) is graded.
    ///
    /// If the shader fails to load, this component disables
    /// itself and the game runs ungraded — never a black screen.
    /// </summary>
    public class PostFX : MonoBehaviour
    {
        // v0.1.12 (Tucker's checklist values): threshold 1.1,
        // intensity ~0.2 — only sun disc / reactor / flame
        // cores / monitor glow bleed, lanterns stop clipping
        // into flat blobs.
        public float Threshold = 1.1f;
        public float SoftKnee = 0.55f;
        public float BloomIntensity = 0.22f;
        // Exposure up a touch + contrast down (v0.1.12) so
        // shadows open up; ACES still rolls highlights off.
        public float Exposure = 1.36f;
        public float Saturation = 1.02f;
        public float Contrast = 1.0f;
        public float Vignette = 0.28f;
        public int Levels = 4;        // F2 tier sets 3 / 4 / 5
        public bool Fxaa = true;

        // God rays (v0.1.11), driven by DayNight.cs.
        public Vector3 SunDirection =
            new Vector3(-0.355f, 0.743f, 0.567f);
        public Color SunTint = new Color(1f, 0.93f, 0.78f);
        public float SunVisibility = 1f; // elevation fade 0..1
        public int ShaftSamples = 48;    // F2: 24 / 48 / 64

        // SSAO (v0.1.12): half-res depth-based ambient
        // occlusion so rocks/crates/props get contact shadows
        // and stop floating. 0 = off (F2 Low).
        public int AoSamples = 12;       // F2: 0 / 12 / 20
        public float AoIntensity = 0.55f;
        public float AoRadius = 0.65f;   // metres

        private Material _material;
        private Camera _camera;
        private bool _failed;

        private void Awake()
        {
            // HDRP has its own post stack (Volume: ACES, bloom,
            // SSAO, vignette) and does not call OnRenderImage;
            // this built-in-RP effect stands down.
            if (IronManGame.HdrpActive)
            {
                _failed = true;
                enabled = false;
                return;
            }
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
                // Depth texture for SSAO (v0.1.12).
                cam.depthTextureMode |= DepthTextureMode.Depth;
            }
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
                        _material.SetVector("_ShaftParams",
                            new Vector4(ShaftSamples, 0.9f,
                                0.96f, 0.5f));
                        SetTexelSize(src);
                        Graphics.Blit(src, shaft, _material, 4);
                    }
                    else shaftIntensity = 0f;
                }
            }

            // SSAO (pass 5) at half res + 4-tap blur (pass 6).
            // Skipped on F2 Low (AoSamples 0); composite then
            // reads intensity 0 and the scene is untouched.
            // v0.1.13 guard: never Blit a pass the shader does
            // not have (stale shader file = invalid pass error).
            RenderTexture ao = null;
            RenderTexture aoBlur = null;
            if (AoSamples > 0 && _camera != null
                && _material.passCount > 6)
            {
                int aw = Mathf.Max(2, src.width / 2);
                int ah = Mathf.Max(2, src.height / 2);
                ao = Temp(aw, ah);
                aoBlur = Temp(aw, ah);
                float tanHalf = Mathf.Tan(
                    _camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
                // x tanHalfFov, y aspect, z radius, w samples
                _material.SetVector("_AoParams", new Vector4(
                    tanHalf, (float)src.width / src.height,
                    AoRadius, AoSamples));
                _material.SetVector("_AoParams2", new Vector4(
                    _camera.farClipPlane, 0.025f, 0f, 0f));
                SetTexelSize(src);
                Graphics.Blit(src, ao, _material, 5);
                _material.SetVector("_TexelSize", new Vector4(
                    1f / aw, 1f / ah, aw, ah));
                Graphics.Blit(ao, aoBlur, _material, 6);
            }

            // Composite + grade (pass 3): scene + bloom + god
            // rays, all pre-ACES so highlights roll off.
            _material.SetTexture("_BloomTex", chain[0]);
            _material.SetTexture("_ShaftTex",
                shaft != null ? shaft : chain[0]);
            _material.SetTexture("_AoTex",
                aoBlur != null ? aoBlur : chain[0]);
            _material.SetFloat("_AoIntensity",
                aoBlur != null ? AoIntensity : 0f);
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
            SetTexelSize(src);
            Graphics.Blit(src, dest, _material, 3);

            for (int i = 0; i < chain.Count; i++)
                RenderTexture.ReleaseTemporary(chain[i]);
            if (shaft != null)
                RenderTexture.ReleaseTemporary(shaft);
            if (ao != null) RenderTexture.ReleaseTemporary(ao);
            if (aoBlur != null)
                RenderTexture.ReleaseTemporary(aoBlur);
        }
    }
}
