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
    /// The Canvas is ScreenSpaceOverlay, so HUD/menus/title text
    /// render after this and stay crisp; only the 3D scene (and
    /// the cave behind the title) is graded.
    ///
    /// If the shader fails to load, this component disables
    /// itself and the game runs ungraded — never a black screen.
    /// </summary>
    public class PostFX : MonoBehaviour
    {
        // Tuned conservative: the crepuscular shaft already reads
        // bright in Tucker's screenshots, so threshold sits where
        // emissives (forge/lamps/reactor at 1.7-3.2x, sky plug,
        // beam) bloom but sunlit rock mostly does not.
        public float Threshold = 0.80f;
        public float SoftKnee = 0.55f;
        public float BloomIntensity = 0.55f;
        // v0.1.9: 1.10 -> 1.25; v0.1.10: -> 1.35 (his project
        // is Gamma colour space; cave still read dark in shot).
        // ACES shoulder keeps shaft/emissive highlights in check.
        public float Exposure = 1.35f;
        public float Saturation = 1.08f;
        public float Contrast = 1.05f;
        public float Vignette = 0.28f;
        public int Levels = 4;        // F2 tier sets 3 / 4 / 5
        public bool Fxaa = true;

        private Material _material;
        private bool _failed;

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
            if (cam != null)
            {
                // HDR target so emissive values above 1 survive
                // to the prefilter instead of clipping at white.
                cam.allowHDR = true;
                cam.allowMSAA = true;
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

            // Composite + grade (pass 3).
            _material.SetTexture("_BloomTex", chain[0]);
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
        }
    }
}
