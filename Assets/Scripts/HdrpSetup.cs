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
            HdrpActive ? 300f : 1f;

        private const string HdrpAsm =
            "Unity.RenderPipelines.HighDefinition.Runtime";
        private const string CoreAsm =
            "Unity.RenderPipelines.Core.Runtime";

        private object _hdrpVolumeProfile;
        private Component _hdrpVolume;
        // v0.1.14 diagnostics: every reflection set that misses
        // is collected and logged once, so a screenshot of the
        // Console tells us exactly which HDRP field names are
        // wrong instead of silently leaving black defaults.
        private static readonly System.Collections.Generic.List<string>
            _hdrpMisses = new System.Collections.Generic.List<string>();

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

        private static bool SetMember(object obj, string name,
            object value)
        {
            if (obj == null)
            {
                _hdrpMisses.Add(name + " (null target)");
                return false;
            }
            try
            {
                Type t = obj.GetType();
                FieldInfo f = t.GetField(name,
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance);
                if (f != null)
                {
                    f.SetValue(obj, ConvertValue(value, f.FieldType));
                    return true;
                }
                PropertyInfo p = t.GetProperty(name,
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance);
                if (p != null && p.CanWrite)
                {
                    p.SetValue(obj,
                        ConvertValue(value, p.PropertyType), null);
                    return true;
                }
                _hdrpMisses.Add(obj.GetType().Name + "." + name);
            }
            catch (Exception e)
            {
                _hdrpMisses.Add(obj.GetType().Name + "." + name
                    + " (" + e.GetType().Name + ")");
            }
            return false;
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
                go.layer = 0; // Default: camera volume mask covers it
                _hdrpVolume = go.AddComponent(volumeType);
                SetMember(_hdrpVolume, "isGlobal", true);
                SetMember(_hdrpVolume, "priority", 1f);
                SetMember(_hdrpVolume, "weight", 1f);
                SetMember(_hdrpVolume, "blendDistance", 0f);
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
                // #101824 family, scaled ~5x: in HDRP physical
                // units the raw hex is effectively black (v0.1.14
                // black-cave hotfix). Still cool slate vs warm
                // sconces, just visible.
                SetParam(env, "staticAmbientColor",
                    new Color(0.30f, 0.42f, 0.62f));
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
                // v0.1.14: fixed EV 9.5 was far too dark for a
                // cave lit by candela-scale points (EV 9.5 is a
                // bright interior; lower EV = brighter). Automatic
                // exposure clamped EV 3.5..11 adapts cave<->valley;
                // fixedExposure 6.5 is the fallback if the mode
                // field name ever misses.
                SetParam(exposure, "mode", 1); // automatic
                SetParam(exposure, "fixedExposure", 6.5f);
                SetParam(exposure, "limitMin", 3.5f);
                SetParam(exposure, "limitMax", 11f);
                SetParam(exposure, "compensation", 0.5f);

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
                SetParam(color, "postExposure", 0.35f);
                SetParam(color, "contrast", -4f);
                SetParam(color, "saturation", 2f);

                object vignette = AddOverride(profile,
                    hd + "Vignette");
                SetParam(vignette, "intensity", 0.28f);
                SetParam(vignette, "smoothness", 0.55f);

                object indirect = AddOverride(profile,
                    hd + "IndirectLightingController");
                SetParam(indirect, "indirectDiffuseLightingMultiplier",
                    1.8f);
                SetParam(indirect, "reflectionLightingMultiplier",
                    1.4f);
                if (_hdrpMisses.Count > 0)
                    Debug.LogWarning("HDRP reflection misses ("
                        + _hdrpMisses.Count + "): "
                        + string.Join(", ", _hdrpMisses));
                else
                    Debug.Log("HDRP volume: all overrides applied.");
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
                if (t == null)
                {
                    _hdrpMisses.Add("type not found: " + typeName);
                    return null;
                }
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
            catch (Exception e)
            {
                _hdrpMisses.Add("AddOverride " + typeName
                    + " (" + e.GetType().Name + ")");
            }
            return null;
        }

        /// <summary>Set a VolumeParameter field: overrideState +
        /// value, handling enum parameters by int.</summary>
        private static void SetParam(object component, string name,
            object value)
        {
            if (component == null)
            {
                _hdrpMisses.Add(name + " (override missing)");
                return;
            }
            try
            {
                FieldInfo f = component.GetType().GetField(name,
                    BindingFlags.Public | BindingFlags.Instance);
                if (f == null)
                {
                    _hdrpMisses.Add(component.GetType().Name
                        + "." + name);
                    return;
                }
                object param = f.GetValue(component);
                if (param == null)
                {
                    _hdrpMisses.Add(component.GetType().Name
                        + "." + name + " (null param)");
                    return;
                }
                SetMember(param, "overrideState", true);
                FieldInfo vf = param.GetType().GetField("value",
                    BindingFlags.Public | BindingFlags.Instance);
                if (vf != null)
                    vf.SetValue(param,
                        ConvertValue(value, vf.FieldType));
                else
                    SetMember(param, "value", value);
            }
            catch (Exception e)
            {
                _hdrpMisses.Add(component.GetType().Name + "."
                    + name + " (" + e.GetType().Name + ")");
            }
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

        /// <summary>v0.1.14 diagnostic: the Console showed 18x
        /// "referenced script (Unknown) is missing" with HDRP
        /// active. The scene itself only references IronManGame
        /// (GUID verified against its .meta), so log the names
        /// of any runtime objects carrying a null component —
        /// next screenshot then identifies them exactly.</summary>
        private void LogMissingScripts()
        {
            try
            {
                var names = new System.Collections.Generic
                    .List<string>();
                foreach (GameObject go in
                    FindObjectsOfType<GameObject>())
                {
                    foreach (Component c in
                        go.GetComponents<Component>())
                        if (c == null) names.Add(go.name);
                }
                if (names.Count > 0)
                    Debug.LogWarning("Missing-script components on: "
                        + string.Join(", ", names));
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
                // v0.1.14: make sure the camera actually sees the
                // global Volume (layer-mask mismatch = volume
                // ignored = default/black HDRP look).
                SetMember(data, "volumeLayerMask", ~0);
                SetMember(data, "volumeAnchor",
                    _camera.transform);
            }
            catch (Exception) { }
        }
    }
}
