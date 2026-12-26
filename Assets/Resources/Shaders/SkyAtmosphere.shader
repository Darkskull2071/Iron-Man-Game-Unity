Shader "IronMan/SkyAtmosphere"
{
    // Atmospheric scattering sky (v0.1.9): simplified analytic
    // Rayleigh + Mie (phase functions + optical-depth extinction),
    // a real sun disc with limb darkening, moon disc, hash stars,
    // and a raymarched volumetric cloud slab (FBM value noise,
    // silver lining toward the sun). Palette colours are computed
    // per-frame in DayNight.cs from sun elevation, so day, sunset
    // and night all come from the same shader. Looking up through
    // the cave roof crack shows this sky (the old emissive sky
    // plug is renderer-disabled, collider kept).
    //
    // Perf: clouds march only above the horizon, steps/octaves
    // are F2-tier uniforms (Low 8/2, Medium 16/3, High 20/3).
    Properties
    {
        _ZenithColor ("Zenith", Color) = (0.08, 0.24, 0.58, 1)
        _HorizonColor ("Horizon", Color) = (0.64, 0.74, 0.84, 1)
        _GroundColor ("Ground", Color) = (0.30, 0.28, 0.24, 1)
        _SunColor ("Sun Colour", Color) = (1, 0.95, 0.86, 1)
        _CloudColor ("Cloud Colour", Color) = (1, 1, 1, 1)
        _SunDir ("Sun Direction", Vector) = (-0.355, 0.743, 0.567, 0)
        _MoonDir ("Moon Direction", Vector) = (0.355, -0.743, -0.567, 0)
        _DayFactor ("Day Factor", Range(0, 1)) = 1
        _NightFactor ("Night Factor", Range(0, 1)) = 0
        _ScatterIntensity ("Scatter Intensity", Float) = 14
        _CloudCoverage ("Cloud Coverage", Range(0, 1)) = 0.5
        _CloudSteps ("Cloud Steps", Float) = 16
        _CloudOctaves ("Cloud Octaves", Float) = 3
    }
    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" }
        ZWrite Off
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _ZenithColor;
            fixed4 _HorizonColor;
            fixed4 _GroundColor;
            fixed4 _SunColor;
            fixed4 _CloudColor;
            float4 _SunDir;
            float4 _MoonDir;
            float _DayFactor;
            float _NightFactor;
            float _ScatterIntensity;
            float _CloudCoverage;
            float _CloudSteps;
            float _CloudOctaves;

            struct appdata
            {
                float4 vertex : POSITION;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 dir : TEXCOORD0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.dir = v.vertex.xyz;
                return o;
            }

            // iq-style hash without sine (cheap, no banding).
            float Hash13(float3 p)
            {
                p = fract(p * 0.3183099
                    + float3(0.11, 0.17, 0.13));
                p *= 17.0;
                return fract(p.x * p.y * p.z
                    * (p.x + p.y + p.z));
            }

            float Noise3(float3 p)
            {
                float3 i = floor(p);
                float3 f = fract(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(
                    lerp(lerp(Hash13(i),
                              Hash13(i + float3(1, 0, 0)), f.x),
                         lerp(Hash13(i + float3(0, 1, 0)),
                              Hash13(i + float3(1, 1, 0)), f.x),
                         f.y),
                    lerp(lerp(Hash13(i + float3(0, 0, 1)),
                              Hash13(i + float3(1, 0, 1)), f.x),
                         lerp(Hash13(i + float3(0, 1, 1)),
                              Hash13(i + float3(1, 1, 1)), f.x),
                         f.y),
                    f.z);
            }

            float Fbm(float3 p)
            {
                float sum = 0.0;
                float amp = 0.5;
                float norm = 0.0;
                for (int i = 0; i < 4; i++)
                {
                    if ((float)i >= _CloudOctaves) break;
                    sum += amp * Noise3(p);
                    norm += amp;
                    p = p * 2.03 + float3(11.3, 7.1, 5.7);
                    amp *= 0.5;
                }
                return sum / max(norm, 0.001);
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 dir = normalize(i.dir);
                float3 sunDir = normalize(_SunDir.xyz);
                float3 moonDir = normalize(_MoonDir.xyz);
                float mu = dot(dir, sunDir);

                // Base gradient (palette from DayNight.cs).
                float gradT = pow(saturate(dir.y), 0.55);
                float3 col = lerp(_HorizonColor.rgb,
                    _ZenithColor.rgb, gradT);

                // Rayleigh + Mie inscatter: phase functions and
                // optical-depth extinction, artistic scale.
                float phaseR = 0.059683 * (1.0 + mu * mu);
                float g = 0.76;
                float phaseM = (1.0 - g * g)
                    / (12.566 * pow(
                        max(1.0 + g * g - 2.0 * g * mu, 0.001),
                        1.5));
                float3 betaR = float3(0.0058, 0.0135, 0.0331);
                float betaM = 0.021;
                float odView = 1.0 / (max(dir.y, 0.0) + 0.15);
                float odSun = min(
                    1.0 / (max(sunDir.y, -0.04) + 0.15), 14.0);
                float3 fex = exp(-(betaR + betaM)
                    * (odView + odSun) * 1.35);
                float3 inscatter = (betaR * phaseR
                        + betaM * phaseM)
                    / (betaR + betaM) * (1.0 - fex);
                col += inscatter * _SunColor.rgb
                    * _ScatterIntensity * _DayFactor;

                // Mie forward-scatter glow around the sun.
                float glow = pow(saturate(mu), 6.0) * 0.30
                    + pow(saturate(mu), 48.0) * 1.1;
                col += _SunColor.rgb * glow * _DayFactor
                    * smoothstep(-0.06, 0.04, sunDir.y);

                // Real sun disc, limb-darkened, HDR for bloom.
                float disc = smoothstep(0.99930, 0.99972, mu);
                float limb = smoothstep(0.99930, 1.0, mu);
                col += _SunColor.rgb * disc
                    * (5.0 + 11.0 * limb)
                    * smoothstep(-0.035, 0.01, sunDir.y);

                // Moon disc at night.
                float moonMu = dot(dir, moonDir);
                float moonDisc = smoothstep(
                    0.99955, 0.99985, moonMu);
                col += float3(0.82, 0.87, 1.0) * moonDisc * 1.6
                    * _NightFactor
                    * smoothstep(-0.02, 0.05, moonDir.y);

                // Stars: hashed direction cells, twinkle, fade
                // near the horizon and by night factor.
                if (_NightFactor > 0.01 && dir.y > 0.02)
                {
                    float3 cell = floor(dir * 260.0);
                    float h = Hash13(cell);
                    float star = step(0.9985, h)
                        * (0.55 + 0.45 * sin(
                            _Time.y * 3.0 + h * 80.0));
                    col += float3(0.9, 0.93, 1.0) * star * 0.85
                        * _NightFactor
                        * smoothstep(0.02, 0.25, dir.y);
                }

                // Volumetric cloud slab: raymarch between two
                // planes, FBM density, front-to-back alpha,
                // height shading + silver lining. Occludes the
                // sun/moon/stars because it composites last.
                if (dir.y > 0.02)
                {
                    float cloudBase = 170.0;
                    float cloudTop = 255.0;
                    float t0 = cloudBase / dir.y;
                    float t1 = cloudTop / dir.y;
                    float dt = (t1 - t0) / _CloudSteps;
                    float transmittance = 1.0;
                    float3 cloudAccum = float3(0, 0, 0);
                    for (int s = 0; s < 24; s++)
                    {
                        if ((float)s >= _CloudSteps) break;
                        float t = t0 + dt * ((float)s + 0.5);
                        float3 p = dir * t;
                        float hNorm = saturate(
                            (p.y - cloudBase)
                            / (cloudTop - cloudBase));
                        float3 sp = p * 0.0055 + float3(
                            _Time.y * 0.011, 0.0,
                            _Time.y * 0.004);
                        float n = Fbm(sp);
                        float density = smoothstep(
                            _CloudCoverage,
                            _CloudCoverage + 0.28, n);
                        density *= sin(3.14159 * hNorm);
                        float a = saturate(
                            density * 2.4 / _CloudSteps);
                        float shade = 0.70 + 0.40 * hNorm;
                        float3 lit = _CloudColor.rgb * shade
                            + _SunColor.rgb
                            * pow(saturate(mu), 10.0)
                            * 0.55 * density * _DayFactor;
                        cloudAccum += transmittance * a * lit;
                        transmittance *= 1.0 - a;
                        if (transmittance < 0.02) break;
                    }
                    float cloudAlpha = (1.0 - transmittance)
                        * smoothstep(0.02, 0.14, dir.y);
                    float3 cloudCol = cloudAccum
                        / max(1.0 - transmittance, 0.001);
                    col = lerp(col, cloudCol, cloudAlpha);
                }

                // Below the horizon: ground haze.
                col = lerp(col, _GroundColor.rgb,
                    1.0 - smoothstep(-0.15, 0.0, dir.y));

                return fixed4(col, 1.0);
            }
            ENDCG
        }
    }
    Fallback Off
}
