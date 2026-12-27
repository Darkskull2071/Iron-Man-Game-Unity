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
            HdrpActive ? 400f : 1f; // v0.1.16 Linear retune (was 900 Gamma-compensating)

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
        private static readonly System.Collections.Generic.List<string>
            _hdrpHits = new System.Collections.Generic.List<string>();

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

        /// <summary>Quiet candidate-name set for pipeline
        /// asset fields (v0.1.16): no miss logging.</summary>
        private static bool SetMemberAny(object obj, object value,
            params string[] names)
        {
            int missesBefore = _hdrpMisses.Count;
            foreach (string name in names)
            {
                if (SetMember(obj, name, value))
                {
                    _hdrpMisses.RemoveRange(missesBefore,
                        _hdrpMisses.Count - missesBefore);
                    return true;
                }
            }
            _hdrpMisses.RemoveRange(missesBefore,
                _hdrpMisses.Count - missesBefore);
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
                // v0.1.16: HDRP 17 field names via candidates;
                // misses here are quiet (defaults are sane) so
                // the Console miss list stays meaningful.
                SetMemberAny(settings, false, "supportRayTracing");
                SetMemberAny(settings, true, "supportVolumetrics");
                SetMemberAny(settings, true,
                    "supportVolumetricClouds");
                SetMemberAny(settings, true, "supportSSAO");
                SetMemberAny(settings, false,
                    "supportScreenSpaceReflection",
                    "supportSSR");
                SetMemberAny(settings, false,
                    "supportSubsurfaceScattering");
                SetMemberAny(settings, false, "supportDistortion");
                SetMemberAny(settings, false,
                    "supportTransparentBackface");
                SetMemberAny(settings, false, "supportMSAA",
                    "supportMultisampleAntiAliasing");
                SetMemberAny(settings, 2048, "shadowMapResolution",
                    "shadowAtlasResolution");
                SetMemberAny(settings, 90f, "maxShadowDistance");
                SetMemberAny(settings, 0.5f, "volumetricFogBudget",
                    "volumetricFogResolutionRatio");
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
                // SkyType: None 0, HDRI 1, PhysicallyBased 2.
                SetParamAny(env, 2, "skyType", "sky");
                // CloudType: None 0, Simple 1, Volumetric 2
                // (v0.1.12-14 set 1 = simple clouds; volumetric
                // is the point of HDRP here).
                SetParamAny(env, 2, "cloudType", "cloudsType");
                // AmbientMode: Dynamic 0, Static 1. HDRP 17
                // renamed the field (v0.1.18 Console: both old
                // candidates missed) — skyAmbientMode is the
                // current name; keep the old ones as fallback.
                SetParamAny(env, 1, "skyAmbientMode",
                    "ambientMode", "ambientLightingMode",
                    "ambientSkyMode");
                // #101824 family, scaled ~5x: in HDRP physical
                // units the raw hex is effectively black (v0.1.14
                // black-cave hotfix). Still cool slate vs warm
                // sconces, just visible.
                // v0.1.15: another ~3x. Cave still far too
                // dark in Tucker's v0.1.14 shot; overshoot and
                // let ACES roll off.
                // v0.1.20: wider candidate net for the static
                // ambient colour (all three old names missed
                // in v0.1.18). If every name still misses, the
                // cave ambient is carried by the bounce/fill
                // lights + reflection probe regardless.
                // HDRP 17 VisualEnvironment has no static
                // ambient *colour* field (skyAmbientMode picks
                // Dynamic/Static sky ambient; colour comes
                // from the sky itself) — every candidate name
                // missed in Tucker's Console through v0.1.23.
                // Accept it: slate ambient is carried by
                // RenderSettings + bounce/fill lights +
                // reflection probe, which is what has been
                // lighting the cave anyway. No more miss log.
                RenderSettings.ambientLight =
                    new Color(0.30f, 0.42f, 0.62f);
                RenderSettings.ambientIntensity = 1.0f;
                // Deprecated Procedural Sky: clear any scene
                // skybox at runtime too, not just in the
                // editor guard — HDRP Physically Based Sky
                // (volume) owns the sky.
                RenderSettings.skybox = null;
                object sky = AddOverride(profile,
                    hd + "PhysicallyBasedSky");
                SetParamAny(sky, 0.6f, "aerosolDensity");
                SetParamAny(sky, 0.76f, "aerosolAnisotropy");
                SetParamAny(sky, 1.2f, "exposure",
                    "skyExposure");
                object clouds = AddOverride(profile,
                    hd + "VolumetricClouds");
                SetParamAny(clouds, true, "enable", "enabled");
                SetParamAny(clouds, 0.6f, "densityMultiplier");
                SetParamAny(clouds, 0.55f, "shapeFactor");
                SetParamAny(clouds, 0.45f, "erosionFactor");

                object fog = AddOverride(profile, hd + "Fog");
                SetParamAny(fog, true, "enabled", "enable");
                SetParamAny(fog, 55f, "meanFreePath");
                SetParamAny(fog, -2f, "baseHeight");
                SetParamAny(fog, 14f, "maximumHeight",
                    "maxHeight");
                SetParamAny(fog, 0.55f, "anisotropy");
                SetParamAny(fog,
                    new Color(0.55f, 0.62f, 0.72f),
                    "albedo", "color", "fogColor");

                object exposure = AddOverride(profile,
                    hd + "Exposure");
                // v0.1.14: fixed EV 9.5 was far too dark for a
                // cave lit by candela-scale points (EV 9.5 is a
                // bright interior; lower EV = brighter). Automatic
                // exposure clamped EV 3.5..11 adapts cave<->valley;
                // fixedExposure 6.5 is the fallback if the mode
                // field name ever misses.
                // v0.1.15: FIXED exposure as primary.
                // Automatic (v0.1.14) either did not apply
                // (field-name miss) or clamped dark; fixed
                // EV 4.25 is very bright for an interior and
                // ACES rolls off the highlights. ExposureMode:
                // Fixed 0, Automatic 1, AutomaticHistogram 2.
                SetParamAny(exposure, 0, "mode",
                    "exposureMode");
                SetParamAny(exposure, 7.0f, "fixedExposure", // v0.1.16 Linear EV
                    "fixedExposureValue");
                SetParamAny(exposure, 2.5f, "limitMin",
                    "minExposure", "exposureLimitMin");
                SetParamAny(exposure, 11f, "limitMax",
                    "maxExposure", "exposureLimitMax");
                SetParamAny(exposure, 0f, "compensation",
                    "exposureCompensation");

                object tonemap = AddOverride(profile,
                    hd + "Tonemapping");
                SetParamAny(tonemap, 2, "mode",
                    "tonemappingMode"); // ACES

                object bloom = AddOverride(profile, hd + "Bloom");
                SetParamAny(bloom, 1.1f, "threshold");
                SetParamAny(bloom, 0.22f, "intensity");
                SetParamAny(bloom, 0.6f, "scatter");

                object ssao = AddOverride(profile,
                    hd + "ScreenSpaceAmbientOcclusion");
                SetParamAny(ssao, 0.75f, "intensity");
                SetParamAny(ssao, 0.35f,
                    "directLightingStrength");
                SetParamAny(ssao, 0.55f, "radius");
                SetParamAny(ssao, 1, "quality"); // medium

                object color = AddOverride(profile,
                    hd + "ColorAdjustments");
                SetParamAny(color, 0.15f, "postExposure");
                SetParamAny(color, -4f, "contrast");
                SetParamAny(color, 2f, "saturation");

                object vignette = AddOverride(profile,
                    hd + "Vignette");
                SetParamAny(vignette, 0.28f, "intensity");
                SetParamAny(vignette, 0.55f, "smoothness");

                object indirect = AddOverride(profile,
                    hd + "IndirectLightingController");
                SetParamAny(indirect, 1.8f,
                    "indirectDiffuseLightingMultiplier",
                    "indirectDiffuseMultiplier");
                SetParamAny(indirect, 1.4f,
                    "reflectionLightingMultiplier",
                    "reflectionMultiplier");
                Debug.Log("HDRP volume applied (" + _hdrpHits.Count
                    + "): " + string.Join(", ", _hdrpHits));
                if (_hdrpMisses.Count > 0)
                    Debug.LogWarning("HDRP reflection misses ("
                        + _hdrpMisses.Count + "): "
                        + string.Join(", ", _hdrpMisses));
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
        private static bool SetParam(object component, string name,
            object value, bool logMiss = true)
        {
            if (component == null)
            {
                if (logMiss)
                    _hdrpMisses.Add(name + " (override missing)");
                return false;
            }
            try
            {
                FieldInfo f = component.GetType().GetField(name,
                    BindingFlags.Public | BindingFlags.Instance);
                if (f == null)
                {
                    if (logMiss)
                        _hdrpMisses.Add(component.GetType().Name
                            + "." + name);
                    return false;
                }
                object param = f.GetValue(component);
                if (param == null)
                {
                    if (logMiss)
                        _hdrpMisses.Add(component.GetType().Name
                            + "." + name + " (null param)");
                    return false;
                }
                SetMember(param, "overrideState", true);
                FieldInfo vf = param.GetType().GetField("value",
                    BindingFlags.Public | BindingFlags.Instance);
                if (vf != null)
                    vf.SetValue(param,
                        ConvertValue(value, vf.FieldType));
                else
                    SetMember(param, "value", value);
                _hdrpHits.Add(component.GetType().Name + "." + name);
                return true;
            }
            catch (Exception e)
            {
                if (logMiss)
                    _hdrpMisses.Add(component.GetType().Name + "."
                        + name + " (" + e.GetType().Name + ")");
                return false;
            }
        }

        /// <summary>v0.1.15: try candidate field names for one
        /// HDRP 17 volume parameter (names shifted across HDRP
        /// versions); log a miss only if every candidate fails,
        /// and log which name actually landed.</summary>
        private static void SetParamAny(object component,
            object value, params string[] names)
        {
            foreach (string name in names)
                if (SetParam(component, name, value, false))
                    return;
            _hdrpMisses.Add((component == null ? "?"
                : component.GetType().Name)
                + ".[" + string.Join("|", names) + "]");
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
                var top = new Vector3(0.8f, 3.5f, 4.6f);
                var bottom = new Vector3(1.7f, 0.05f, 3.85f);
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
                        new Vector3(2.6f, 3.8f, 2.4f));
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
                        new Vector3(2.6f, 3.8f, 2.4f));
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
                    FindObjectsByType<GameObject>(FindObjectsSortMode.None))
                {
                    foreach (Component c in
                        go.GetComponents<Component>())
                        if (c == null) names.Add(go.name);
                    // v0.1.16: note only — destroying the
                    // GameObject would take real components
                    // with it; names identify the source.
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
