using System.Collections.Generic;
using UnityEngine;

namespace IronManGame
{
    /// <summary>
    /// Day/night cycle + atmospheric sky driving (v0.1.9).
    ///
    /// One clock drives everything: the sun directional light
    /// (becoming moonlight at night, shadows throughout), the
    /// SkyAtmosphere skybox (Rayleigh/Mie scattering, real sun
    /// disc, volumetric clouds, stars), trilight ambient, fog,
    /// and the crepuscular shaft + sun spot in the cave (fade
    /// out at night, warm at sunset, full strength late
    /// morning).
    ///
    /// Deterministic start: 10:00 every launch, so the title
    /// screen matches the established look. Full cycle is
    /// 600 s (10 min) of gameplay; the clock only advances
    /// while Playing, so menus stay at the start time.
    ///
    /// Stylised sun path: fixed azimuth (the same SSW azimuth
    /// the cave shaft was authored for), elevation swings
    /// -55..+55 degrees. That keeps the shaft geometry aligned
    /// with the real sun patch through the roof crack all day
    /// instead of the two drifting apart.
    /// </summary>
    public partial class IronManGame
    {
        private const float DayCycleSeconds = 600f;
        private const float DayStartHour = 10f;
        private const float MaxSunElevationDeg = 55f;
        // Horizontal sun azimuth, matching the authored shaft:
        // sun direction at 10:00 is (-0.355, 0.743, 0.567).
        private static readonly Vector3 SunAzimuth =
            new Vector3(-0.53f, 0f, 0.848f).normalized;

        private float _dayHour = DayStartHour;
        private Material _skyMat;      // null = fallback sky
        private Light _sunSpot;
        private readonly List<Material> _shaftMats =
            new List<Material>();
        private readonly List<float> _shaftBaseIntensity =
            new List<float>();

        private static float SStep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        private static Color Palette(Color night, Color day,
            Color sunset, float dayFactor, float sunsetFactor)
        {
            Color c = Color.Lerp(night, day, dayFactor);
            return Color.Lerp(c, sunset, sunsetFactor * 0.85f);
        }

        private void UpdateDayNight(float dt)
        {
            _dayHour = (_dayHour + dt * 24f / DayCycleSeconds) % 24f;

            // Elevation: +55 at noon, 0 at 06:00/18:00, -55 at
            // midnight. At the 10:00 start it is ~47.6 degrees,
            // reproducing the original fixed sun.
            float elevDeg = MaxSunElevationDeg * Mathf.Sin(
                Mathf.PI * (_dayHour - 6f) / 12f);
            float elevRad = elevDeg * Mathf.Deg2Rad;
            float elevSin = Mathf.Sin(elevRad);
            Vector3 sunDir = SunAzimuth * Mathf.Cos(elevRad)
                + Vector3.up * elevSin;

            float moonElevDeg = Mathf.Clamp(-elevDeg, 0f, 55f)
                * 0.9f;
            float moonRad = moonElevDeg * Mathf.Deg2Rad;
            Vector3 moonDir = -SunAzimuth * Mathf.Cos(moonRad)
                + Vector3.up * Mathf.Sin(moonRad);

            float dayFactor = SStep(-0.08f, 0.18f, elevSin);
            float sunsetFactor = (1f - SStep(0.05f, 0.38f, elevSin))
                * SStep(-0.12f, 0.0f, elevSin);
            float nightFactor = 1f - dayFactor;

            Color zenith = Palette(
                new Color(0.008f, 0.012f, 0.032f),
                new Color(0.08f, 0.24f, 0.58f),
                new Color(0.10f, 0.15f, 0.36f),
                dayFactor, sunsetFactor);
            Color horizon = Palette(
                new Color(0.030f, 0.045f, 0.085f),
                new Color(0.64f, 0.74f, 0.84f),
                new Color(0.99f, 0.42f, 0.16f),
                dayFactor, sunsetFactor);
            Color ground = Palette(
                new Color(0.012f, 0.014f, 0.020f),
                new Color(0.30f, 0.28f, 0.24f),
                new Color(0.32f, 0.20f, 0.14f),
                dayFactor, sunsetFactor);
            Color sunColor = Color.Lerp(
                new Color(1f, 0.42f, 0.15f),
                new Color(1f, 0.95f, 0.86f),
                SStep(0.02f, 0.42f, elevSin));
            Color cloudColor = Palette(
                new Color(0.05f, 0.06f, 0.09f),
                new Color(1.02f, 1.0f, 0.98f),
                new Color(0.95f, 0.50f, 0.32f),
                dayFactor, sunsetFactor);

            // Sun / moon directional light (shadows throughout).
            if (_sun != null)
            {
                if (elevDeg > -3f)
                {
                    _sun.transform.rotation =
                        Quaternion.LookRotation(-sunDir);
                    _sun.color = sunColor;
                    // HDRP lux vs built-in unitless (v0.1.12).
                    _sun.intensity = (HdrpActive ? 90000f : 1.55f)
                        * SStep(-0.02f, 0.22f, elevSin);
                }
                else
                {
                    _sun.transform.rotation =
                        Quaternion.LookRotation(-moonDir);
                    _sun.color = new Color(0.55f, 0.65f, 0.90f);
                    _sun.intensity = (HdrpActive ? 900f : 0.38f)
                        * SStep(0.02f, 0.25f,
                            Mathf.Sin(moonRad));
                }
            }

            // Sky shader uniforms.
            if (_skyMat != null)
            {
                _skyMat.SetColor("_ZenithColor", zenith);
                _skyMat.SetColor("_HorizonColor", horizon);
                _skyMat.SetColor("_GroundColor", ground);
                _skyMat.SetColor("_SunColor", sunColor);
                _skyMat.SetColor("_CloudColor", cloudColor);
                _skyMat.SetVector("_SunDir", sunDir);
                _skyMat.SetVector("_MoonDir", moonDir);
                _skyMat.SetFloat("_DayFactor", dayFactor);
                _skyMat.SetFloat("_NightFactor", nightFactor);
                _skyMat.SetFloat("_ScatterIntensity",
                    14f * dayFactor);
            }

            // Ambient (v0.1.12): dark blue-grey slate shadow
            // fill — Tucker's #101824 (0.063, 0.094, 0.141)
            // scaled ~6x for our gamma/ACES exposure so shadows
            // lift visibly but stay dark and cool against the
            // warm sconces. Ground stays warm (bounce). Night
            // floor is the slate colour nearly unscaled.
            RenderSettings.ambientSkyColor = Palette(
                new Color(0.10f, 0.14f, 0.22f),
                new Color(0.57f, 0.71f, 0.95f),
                new Color(0.40f, 0.36f, 0.42f),
                dayFactor, sunsetFactor);
            RenderSettings.ambientEquatorColor = Palette(
                new Color(0.08f, 0.11f, 0.18f),
                new Color(0.51f, 0.59f, 0.72f),
                new Color(0.42f, 0.34f, 0.32f),
                dayFactor, sunsetFactor);
            RenderSettings.ambientGroundColor = Palette(
                new Color(0.06f, 0.06f, 0.09f),
                new Color(0.63f, 0.47f, 0.30f),
                new Color(0.36f, 0.24f, 0.16f),
                dayFactor, sunsetFactor);
            RenderSettings.ambientIntensity = 1.60f;
            // Exp2 haze (v0.1.12): subtle in the cave, depth
            // cueing in the valley; colour dimmed from horizon
            // so the cave interior doesn't wash blue.
            RenderSettings.fogColor = horizon * 0.62f;
            RenderSettings.fogDensity = Mathf.Lerp(
                0.0090f, 0.0070f, dayFactor);

            // Crepuscular shaft + sun spot follow the sun:
            // full strength late morning, warm and fading at
            // sunset, gone at night.
            float shaftFactor = SStep(0.10f, 0.42f, elevSin)
                * (0.55f + 0.45f * SStep(0.42f, 0.70f, elevSin));
            Color shaftColor = Color.Lerp(
                new Color(1f, 0.55f, 0.28f),
                new Color(1f, 0.93f, 0.78f),
                SStep(0.05f, 0.45f, elevSin));
            for (int i = 0; i < _shaftMats.Count; i++)
            {
                Material mat = _shaftMats[i];
                float intensity = _shaftBaseIntensity[i]
                    * shaftFactor;
                if (mat.HasProperty("_Intensity"))
                {
                    mat.SetColor("_Color", shaftColor);
                    mat.SetFloat("_Intensity", intensity);
                }
                else
                {
                    // Additive Standard fallback material.
                    mat.SetColor("_EmissionColor",
                        shaftColor * intensity);
                }
            }
            if (_sunSpot != null)
            {
                _sunSpot.color = shaftColor;
                _sunSpot.intensity = (HdrpActive ? 20000f : 1.35f)
                    * shaftFactor;
            }
            // Real god rays (v0.1.11): PostFX radial-blurs the
            // bright sky/sun toward this direction. Visibility
            // fades in from just below the horizon so sunset
            // rays still rake through the crack, gone at night.
            if (_postFx != null)
            {
                _postFx.SunDirection = sunDir;
                _postFx.SunTint = shaftColor;
                _postFx.SunVisibility =
                    SStep(-0.03f, 0.18f, elevSin);
            }
        }
    }
}
