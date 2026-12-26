using System;
using System.Collections;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace IronManGame
{
    /// <summary>
    /// HDRP migration (v0.1.12), reflection-based by design.
    ///
    /// Why reflection: this update arrives through the in-game
    /// updater while the editor is running. The new code and
    /// Packages/manifest.json (HDRP 17.0.3) land together, and
    /// Unity then downloads/imports the HDRP package. If this
    /// code referenced HDRP types at compile time, every script
    /// would fail to compile until that import finished — and
    /// forever if the download failed. With reflection the game
    /// compiles either way: HDRP present -> full HDRP path;
    /// HDRP absent -> the proven built-in RP path (custom
    /// PostFX, sky shader, god rays) keeps running.
    ///
    /// What it sets up when HDRP is present:
    /// - HDRenderPipelineAsset created in code, Ally-tuned
    ///   (no ray tracing, modest shadow/volumetric settings),
    ///   assigned as the default + quality render pipeline.
    /// - A global Volume: Physically Based Sky, volumetric
    ///   clouds, volumetric fog, ACES tonemapping, bloom at
    ///   threshold 1.1 / intensity 0.22, SSAO, vignette,
    ///   fixed exposure, slate ambient via indirect controls.
    /// - Local volumetric fog volume in the cave sun shaft
    ///   (replaces the fake cone mesh) lit by the crack
    ///   SpotLight with soft shadows.
    ///
    /// Physical light units: HDRP directional = lux, point/spot
    /// = candela. PointLightScale converts our authored
    /// built-in intensities; DayNight scales sun/spot.
    /// </summary>
    public partial class IronManGame
    {
        public static bool HdrpActive { get; private set; }

        /// <summary>Built-in point intensity -> HDRP candela.</summary>
        public static float PointLightScale =>
            HdrpActive ? 55f : 1f;

        private const string HdrpAsm =
            "Unity.RenderPipelines.HighDefinition.Runtime";
        private const string CoreAsm =
            "Unity.RenderPipelines.Core.Runtime";

        private object _hdrpVolumeProfile;
        private Component _hdrpVolume;

        private static Type FindType(string fullName, string asm)
        {
            Type t = Type.GetType(fullName + ", " + asm);
            if (t != null) return t;
            foreach (Assembly a in AppDomain.CurrentDomain
                         .GetAssemblies())
            {
                t = a.GetType(fullName);
                if (t != null) return t;
            }
            return null;
        }

        private static void SetMember(object obj, string name,
            object value)
        {
            if (obj == null) return;
            try
            {
                Type t = obj.GetType();
                FieldInfo f = t.GetField(name,
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance);
                if (f != null)
                {
                    f.SetValue(obj, ConvertValue(value, f.FieldType));
                    return;
                }
                PropertyInfo p = t.GetProperty(name,
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance);
                if (p != null && p.CanWrite)
                    p.SetValue(obj,
                        ConvertValue(value, p.PropertyType), null);
            }
            catch (Exception) { /* best effort, documented */ }
        }

        private static object ConvertValue(object value, Type target)
        {
            if (value == null) return null;
            if (target.IsInstanceOfType(value)) return value;
            if (target.IsEnum)
                return Enum.ToObject(target, value);
            return Convert.ChangeType(value, target);
        }

        private static object GetMember(object obj, string name)
        {
            if (obj == null) return null;
            try
            {
                Type t = obj.GetType();
                FieldInfo f = t.GetField(name,
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance);
                if (f != null) return f.GetValue(obj);
                PropertyInfo p = t.GetProperty(name,
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance);
                if (p != null) return p.GetValue(obj, null);
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>Call first in Awake, before any material or
        /// light is created.</summary>
        private void SetupHdrp()
        {
            HdrpActive = false;
            try
            {
                Type assetType = FindType(
                    "UnityEngine.Rendering.HighDefinition."
                    + "HDRenderPipelineAsset", HdrpAsm);
                if (assetType == null)
                {
                    Debug.Log("HDRP package not present yet; "
                        + "running built-in RP fallback. Restart "
                        + "Unity after the package imports.");
                    return;
                }
                var asset = ScriptableObject.CreateInstance(assetType);
                asset.name = "HDRP_Ally_Runtime";
                TuneHdrpAsset(asset);

                Type graphicsSettings = FindType(
                    "UnityEngine.Rendering.GraphicsSettings", CoreAsm);
                if (graphicsSettings != null)
                {
                    PropertyInfo prop = graphicsSettings.GetProperty(
                        "defaultRenderPipeline",
                        BindingFlags.Public | BindingFlags.Static);
                    if (prop != null)
                        prop.SetValue(null, asset, null);
                }
                // QualitySettings.renderPipeline (core module).
                try
                {
                    PropertyInfo qp = typeof(QualitySettings)
                        .GetProperty("renderPipeline",
                            BindingFlags.Public
                            | BindingFlags.Static);
                    if (qp != null) qp.SetValue(null, asset, null);
                }
                catch (Exception) { }

                HdrpActive = true;
                BuildHdrpVolume();
                Debug.Log("HDRP active (runtime pipeline asset, "
                    + "ROG Ally tuning).");
            }
            catch (Exception e)
            {
                HdrpActive = false;
                Debug.LogWarning("HDRP setup failed, built-in RP "
                    + "fallback: " + e.Message);
            }
        }

        /// <summary>Ally tuning on the pipeline asset's render
        /// pipeline settings struct. Every set is best-effort:
        /// field names vary slightly across HDRP versions and a
        /// miss leaves the (sane) default.</summary>
        private void TuneHdrpAsset(object asset)
        {
            // m_RenderPipelineSettings is a struct: box, mutate,
            // write back. Also try the platform copy.
            foreach (string fieldName in new[]
            {
                "m_RenderPipelineSettings",
                "currentPlatformRenderPipelineSettings"
            })
            {
                object settings = GetMember(asset, fieldName);
                if (settings == null) continue;
                // No ray tracing / path tracing on the Ally.
                SetMember(settings, "supportRayTracing", false);
                // Volumetrics + clouds are the point of HDRP here.
                SetMember(settings, "supportVolumetrics", true);
                SetMember(settings, "supportVolumetricClouds", true);
                SetMember(settings, "supportSSAO", true);
                SetMember(settings, "supportScreenSpaceReflection",
                    false);
                SetMember(settings, "supportSubsurfaceScattering",
                    false);
                SetMember(settings, "supportDistortion", false);
                SetMember(settings, "supportTransparentBackface",
                    false);
                // MSAA off: TAA in the camera data instead.
                SetMember(settings, "supportMSAA", false);
                // Shadow atlas modest for 1080p iGPU.
                SetMember(settings, "shadowMapResolution", 2048);
                SetMember(settings, "shadowAtlasResolution", 2048);
                SetMember(settings, "maxShadowDistance", 90f);
                // Volumetric fog resolution fraction (Ally).
                SetMember(settings, "volumetricFogBudget", 0.5f);
                SetMember(settings, "volumetricFogResolutionRatio",
                    0.5f);
                SetMember(asset, fieldName, settings);
            }
        }

        /// <summary>Global Volume with the cinematic stack:
        /// physically based sky + volumetric clouds + fog,
        /// ACES, bloom 1.1/0.22, SSAO, vignette, fixed exposure.
        /// All override sets are reflection best-effort.</summary>
        private void BuildHdrpVolume()
        {
            try
            {
                Type volumeType = FindType(
                    "UnityEngine.Rendering.Volume", CoreAsm);
                Type profileType = FindType(
                    "UnityEngine.Rendering.VolumeProfile", CoreAsm);
                if (volumeType == null || profileType == null)
                    return;
                var go = new GameObject("HDRP Global Volume");
                _hdrpVolume = go.AddComponent(volumeType);
                SetMember(_hdrpVolume, "isGlobal", true);
                SetMember(_hdrpVolume, "priority", 1f);
                object profile = ScriptableObject
                    .CreateInstance(profileType);
                profileType.GetField("name")?.SetValue(profile,
                    "HDRP_Cinematic");
                SetMember(_hdrpVolume, "profile", profile);
                SetMember(_hdrpVolume, "sharedProfile", profile);
                _hdrpVolumeProfile = profile;

                string hd = "UnityEngine.Rendering.HighDefinition.";
                // Sky: 2 = Physically Based Sky in HDRP's
                // registered sky types.
                object env = AddOverride(profile,
                    hd + "VisualEnvironment");
                SetParam(env, "skyType", 2);
                SetParam(env, "cloudType", 1); // volumetric clouds
                SetParam(env, "ambientMode", 1); // static ambient
                SetParam(env, "staticAmbientColor",
                    new Color(0.063f, 0.094f, 0.141f)); // #101824
                object sky = AddOverride(profile,
                    hd + "PhysicallyBasedSky");
                SetParam(sky, "aerosolDensity", 0.6f);
                SetParam(sky, "aerosolAnisotropy", 0.76f);
                object clouds = AddOverride(profile,
                    hd + "VolumetricClouds");
                SetParam(clouds, "enable", true);
                SetParam(clouds, "densityMultiplier", 0.6f);
                SetParam(clouds, "shapeFactor", 0.55f);
                SetParam(clouds, "erosionFactor", 0.45f);

                object fog = AddOverride(profile, hd + "Fog");
                SetParam(fog, "enabled", true);
                SetParam(fog, "meanFreePath", 55f);
                SetParam(fog, "baseHeight", -2f);
                SetParam(fog, "maximumHeight", 14f);
                SetParam(fog, "anisotropy", 0.55f);

                object exposure = AddOverride(profile,
                    hd + "Exposure");
                SetParam(exposure, "mode", 0); // fixed
                SetParam(exposure, "fixedExposure", 9.5f);

                object tonemap = AddOverride(profile,
                    hd + "Tonemapping");
                SetParam(tonemap, "mode", 2); // ACES

                object bloom = AddOverride(profile, hd + "Bloom");
                SetParam(bloom, "threshold", 1.1f);
                SetParam(bloom, "intensity", 0.22f);
                SetParam(bloom, "scatter", 0.6f);

                object ssao = AddOverride(profile,
                    hd + "ScreenSpaceAmbientOcclusion");
                SetParam(ssao, "intensity", 0.75f);
                SetParam(ssao, "directLightingStrength", 0.35f);
                SetParam(ssao, "radius", 0.55f);
                SetParam(ssao, "quality", 1); // medium

                object color = AddOverride(profile,
                    hd + "ColorAdjustments");
                SetParam(color, "postExposure", 0.15f);
                SetParam(color, "contrast", -4f);
                SetParam(color, "saturation", 2f);

                object vignette = AddOverride(profile,
                    hd + "Vignette");
                SetParam(vignette, "intensity", 0.28f);
                SetParam(vignette, "smoothness", 0.55f);

                object indirect = AddOverride(profile,
                    hd + "IndirectLightingController");
                SetParam(indirect, "indirectDiffuseLightingMultiplier",
                    1.25f);
                SetParam(indirect, "reflectionLightingMultiplier",
                    1.1f);
            }
            catch (Exception e)
            {
                Debug.LogWarning("HDRP volume setup partial: "
                    + e.Message);
            }
        }

        private object AddOverride(object profile, string typeName)
        {
            try
            {
                Type t = FindType(typeName, HdrpAsm);
                if (t == null) return null;
                MethodInfo add = profile.GetType().GetMethod("Add",
                    new[] { typeof(Type), typeof(bool) });
                if (add != null)
                    return add.Invoke(profile,
                        new object[] { t, true });
                add = profile.GetType().GetMethod("Add",
                    new[] { typeof(Type) });
                if (add != null)
                    return add.Invoke(profile, new object[] { t });
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>Set a VolumeParameter field: overrideState +
        /// value, handling enum parameters by int.</summary>
        private static void SetParam(object component, string name,
            object value)
        {
            if (component == null) return;
            try
            {
                FieldInfo f = component.GetType().GetField(name,
                    BindingFlags.Public | BindingFlags.Instance);
                if (f == null) return;
                object param = f.GetValue(component);
                if (param == null) return;
                SetMember(param, "overrideState", true);
                FieldInfo vf = param.GetType().GetField("value",
                    BindingFlags.Public | BindingFlags.Instance);
                if (vf != null)
                    vf.SetValue(param,
                        ConvertValue(value, vf.FieldType));
                else
                    SetMember(param, "value", value);
            }
            catch (Exception) { }
        }

        /// <summary>Local volumetric fog in the sun shaft
        /// (replaces the fake cone): a tilted box from crack to
        /// floor patch that the crack SpotLight + sun scatter
        /// through. Best-effort reflection; dust motes remain
        /// either way.</summary>
        private void BuildHdrpShaftVolume(Transform w)
        {
            if (!HdrpActive) return;
            try
            {
                Type fogType = FindType(
                    "UnityEngine.Rendering.HighDefinition."
                    + "LocalVolumetricFog", HdrpAsm);
                if (fogType == null) return;
                var top = new Vector3(1.3f, 7.15f, 4.1f);
                var bottom = new Vector3(4.74f, 0.05f, -1.39f);
                var go = new GameObject("ShaftVolumetricFog");
                go.transform.SetParent(w, false);
                go.transform.position = (top + bottom) * 0.5f;
                go.transform.rotation = Quaternion.FromToRotation(
                    Vector3.up, (top - bottom).normalized);
                Component fog = go.AddComponent(fogType);
                // Parameters live in a struct field on the
                // component in HDRP 17; mutate and write back.
                object parameters = GetMember(fog, "parameters");
                if (parameters != null)
                {
                    SetMember(parameters, "size",
                        new Vector3(4.6f, 8.2f, 4.2f));
                    SetMember(parameters, "albedo",
                        new Color(1f, 0.95f, 0.86f));
                    SetMember(parameters, "meanFreePath", 7f);
                    SetMember(parameters, "anisotropy", 0.65f);
                    SetMember(parameters, "blendDistance", 1.2f);
                    SetMember(fog, "parameters", parameters);
                }
                else
                {
                    SetMember(fog, "size",
                        new Vector3(4.6f, 8.2f, 4.2f));
                    SetMember(fog, "meanFreePath", 7f);
                }
            }
            catch (Exception) { }
        }

        /// <summary>HDAdditionalLightData volumetric dimmer so
        /// sconces/spot contribute to fog scattering.</summary>
        private void HdrpLightVolumetrics(Light light, float dimmer)
        {
            if (!HdrpActive || light == null) return;
            try
            {
                Type t = FindType(
                    "UnityEngine.Rendering.HighDefinition."
                    + "HDAdditionalLightData", HdrpAsm);
                if (t == null) return;
                Component data = light.gameObject.GetComponent(t)
                    ?? light.gameObject.AddComponent(t);
                SetMember(data, "volumetricDimmer", dimmer);
                SetMember(data, "volumetricShadowDimmer", dimmer);
            }
            catch (Exception) { }
        }

        /// <summary>Camera AA in HDRP: TAA Medium/High, FXAA Low
        /// (MSAA off in the asset for Ally perf).</summary>
        private void HdrpCameraAa(int qualityLevel)
        {
            if (!HdrpActive || _camera == null) return;
            try
            {
                Type t = FindType(
                    "UnityEngine.Rendering.HighDefinition."
                    + "HDAdditionalCameraData", HdrpAsm);
                if (t == null) return;
                Component data = _camera.gameObject.GetComponent(t)
                    ?? _camera.gameObject.AddComponent(t);
                // AntialiasingMode: None 0, FXAA 1, TAA 2, SMAA 3
                SetMember(data, "antialiasing",
                    qualityLevel == 0 ? 1 : 2);
            }
            catch (Exception) { }
        }
    }
}
