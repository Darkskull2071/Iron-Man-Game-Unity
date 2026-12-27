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
    /// Sun path (v0.1.13): elevation swings -55..+55 degrees
    /// and azimuth sweeps through the day, so the real
    /// directional sun rakes through the roof crack at a
    /// changing angle and the light pool moves across the
    /// cave floor. The shaft meshes, sun spot and shaft dust
    /// are rotated onto the actual sun direction every frame
    /// so rays, pool and shadows always agree. At the 10:00
    /// start the angle matches the authored v0.1.11 look.
    /// </summary>
    public partial class IronManGame
    {
        private const float DayCycleSeconds = 600f;
        private const float DayStartHour = 10f;
        private const float MaxSunElevationDeg = 55f;
        // Authored shaft travel direction (crack -> floor
        // patch at 10:00); shaft pieces rotate from this onto
        // the live sun travel direction.
        private static readonly Vector3 ShaftAuthoredDir =
            new Vector3(0.355f, -0.743f, -0.567f).normalized;
        private static readonly Vector3 CrackTop =
            new Vector3(-0.28f, 4.85f, 2.24f);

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
            // Azimuth sweep: -48 deg at 06:00, -32 deg at the
            // 10:00 start (authored look), -8 deg by 18:00.
            float azDeg = Mathf.Clamp(
                -32f + (_dayHour - 10f) * 4f, -52f, -4f);
            float azRad = azDeg * Mathf.Deg2Rad;
            var sunAzimuth = new Vector3(
                Mathf.Sin(azRad), 0f, Mathf.Cos(azRad));
            Vector3 sunDir = sunAzimuth * Mathf.Cos(elevRad)
                + Vector3.up * elevSin;

            float moonElevDeg = Mathf.Clamp(-elevDeg, 0f, 55f)
                * 0.9f;
            float moonRad = moonElevDeg * Mathf.Deg2Rad;
            Vector3 moonDir = -sunAzimuth * Mathf.Cos(moonRad)
                + Vector3.up * Mathf.Sin(moonRad);

            float dayFactor = SStep(-0.08f, 0.18f, elevSin);
            float sunsetFactor = (1f - SStep(0.05f, 0.38f, elevSin))
                * SStep(-0.12f, 0.0f, elevSin);
            float nightFactor = 1f - dayFactor;
            // Lamp system eases intensity with the clock
            // (v0.1.22): stronger at night, calmer by day.
            _lampDayFactor = dayFactor;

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
                    // v0.1.13: stronger real sun so the crack
                    // pool/shadows read clearly; procedural
                    // lamps fill the rest of the cave.
                    _sun.intensity = 1.80f
                        * SStep(-0.02f, 0.22f, elevSin);
                }
                else
                {
                    _sun.transform.rotation =
                        Quaternion.LookRotation(-moonDir);
                    _sun.color = new Color(0.55f, 0.65f, 0.90f);
                    _sun.intensity = 0.38f * SStep(0.02f, 0.25f,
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

            // Ambient: v0.1.11 balance pass — day values up
            // ~45% (Tucker's v0.1.10 video: cave near-black
            // away from the shaft, props floating in void),
            // warm dusk, blue night floor up only slightly so
            // night stays clearly darker than day.
            RenderSettings.ambientSkyColor = Palette(
                new Color(0.13f, 0.16f, 0.24f),
                new Color(0.62f, 0.64f, 0.68f),
                new Color(0.58f, 0.42f, 0.34f),
                dayFactor, sunsetFactor);
            RenderSettings.ambientEquatorColor = Palette(
                new Color(0.10f, 0.11f, 0.16f),
                new Color(0.56f, 0.52f, 0.46f),
                new Color(0.55f, 0.40f, 0.30f),
                dayFactor, sunsetFactor);
            RenderSettings.ambientGroundColor = Palette(
                new Color(0.07f, 0.07f, 0.10f),
                new Color(0.38f, 0.34f, 0.28f),
                new Color(0.34f, 0.24f, 0.18f),
                dayFactor, sunsetFactor);
            RenderSettings.ambientIntensity = 0.80f; // v0.1.17 dark cave
            // Cave haze (v0.1.13): warm dust-grey fog, denser
            // than the old outdoor fog so lamp/sun light has
            // air to read against inside the cave.
            RenderSettings.fogColor = Palette(
                new Color(0.05f, 0.05f, 0.07f),
                new Color(0.30f, 0.27f, 0.22f),
                new Color(0.34f, 0.22f, 0.16f),
                dayFactor, sunsetFactor);
            // v0.1.15: bigger chamber, thinner fog so the far
            // wall stays readable.
            RenderSettings.fogDensity = Mathf.Lerp(
                0.011f, 0.0085f, dayFactor);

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
                _sunSpot.intensity = 1.35f * shaftFactor;
                // Spot pool follows the real sun angle.
                _sunSpot.transform.rotation =
                    Quaternion.LookRotation(-sunDir);
            }
            // Shaft meshes + dust rotate onto the live sun
            // travel direction around the crack (v0.1.13), so
            // the visible beam always matches the directional
            // light pool and its shadows.
            Quaternion shaftRot = Quaternion.FromToRotation(
                ShaftAuthoredDir, -sunDir);
            foreach (GameObject piece in _shaftPieces)
                piece.transform.rotation = shaftRot;
            if (_shaftDust != null)
                _shaftDust.transform.position =
                    CrackTop - sunDir * 7.4f;
            // Real god rays (v0.1.11): PostFX radial-blurs the
            // bright sky/sun toward this direction. Visibility
            // fades in from just below the horizon so sunset
            // rays still rake through the crack, gone at night.
            if (_postFx != null)
            {
                _postFx.SunDirection = sunDir;
                _postFx.SunTint = shaftColor;
                // Rays only while the sun is high enough to
                // actually shine down through the crack.
                _postFx.SunVisibility =
                    SStep(0.08f, 0.35f, elevSin);
            }
        }
    }
}
