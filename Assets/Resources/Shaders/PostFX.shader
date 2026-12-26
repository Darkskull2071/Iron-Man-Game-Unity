Shader "IronMan/PostFX"
{
    // Bloom + color grading (v0.1.7). Built-in RP, no
    // post-processing package: PostFX.cs drives this shader from
    // OnRenderImage with Graphics.Blit pass indices:
    //   0 = bloom prefilter (soft-knee threshold, half res)
    //   1 = 13-tap downsample
    //   2 = tent upsample (additive, accumulates into the
    //       larger level so every scale contributes)
    //   3 = composite: scene + bloom + god rays, ACES filmic
    //       tonemap, saturation/contrast, vignette, light FXAA
    //   4 = god rays (v0.1.11): bright-pass occlusion mask +
    //       radial blur toward the sun screen position
    //   5 = SSAO (v0.1.12): half-res depth ambient occlusion
    //   6 = SSAO blur (4-tap)
    // Lives in Resources so code can load it in editor and build.
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
    }
    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        CGINCLUDE
        #include "UnityCG.cginc"

        sampler2D _MainTex;
        float4 _TexelSize; // xy = 1/size of _MainTex, zw = size

        struct v2f
        {
            float4 pos : SV_POSITION;
            float2 uv : TEXCOORD0;
        };

        v2f vert(appdata_img v)
        {
            v2f o;
            o.pos = UnityObjectToClipPos(v.vertex);
            o.uv = v.texcoord;
            // Graphics.Blit orients the quad for the
            // destination, so uv samples _MainTex directly.
            return o;
        }

        float Luminance(float3 c)
        {
            return dot(c, float3(0.2126, 0.7152, 0.0722));
        }
        ENDCG

        // ---- Pass 0: prefilter -------------------------------
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragPrefilter

            // x = threshold, y = threshold - knee,
            // z = 2 * knee, w = 0.25 / knee
            float4 _ThresholdParams;

            float3 ApplyThreshold(float3 c)
            {
                float brightness = max(c.r, max(c.g, c.b));
                float soft = brightness - _ThresholdParams.y;
                soft = clamp(soft, 0.0, _ThresholdParams.z);
                soft = soft * soft * _ThresholdParams.w;
                float contribution = max(soft,
                    brightness - _ThresholdParams.x);
                contribution /= max(brightness, 0.00001);
                return c * contribution;
            }

            fixed4 fragPrefilter(v2f i) : SV_Target
            {
                // 4-tap box around the texel to kill fireflies
                // before the half-res threshold.
                float2 d = _TexelSize.xy;
                float3 c = tex2D(_MainTex, i.uv + d * float2(-1, -1)).rgb
                    + tex2D(_MainTex, i.uv + d * float2( 1, -1)).rgb
                    + tex2D(_MainTex, i.uv + d * float2(-1,  1)).rgb
                    + tex2D(_MainTex, i.uv + d * float2( 1,  1)).rgb;
                c *= 0.25;
                // Clamp absurd HDR spikes (sun disc, beam core)
                // so one pixel cannot flood the whole chain.
                c = min(c, 8.0);
                return fixed4(ApplyThreshold(c), 1.0);
            }
            ENDCG
        }

        // ---- Pass 1: 13-tap downsample -----------------------
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDown

            fixed4 fragDown(v2f i) : SV_Target
            {
                float2 d = _TexelSize.xy;
                float3 a = tex2D(_MainTex, i.uv + d * float2(-2, -2)).rgb;
                float3 b = tex2D(_MainTex, i.uv + d * float2( 0, -2)).rgb;
                float3 c = tex2D(_MainTex, i.uv + d * float2( 2, -2)).rgb;
                float3 e = tex2D(_MainTex, i.uv + d * float2(-2,  0)).rgb;
                float3 f = tex2D(_MainTex, i.uv).rgb;
                float3 g = tex2D(_MainTex, i.uv + d * float2( 2,  0)).rgb;
                float3 h = tex2D(_MainTex, i.uv + d * float2(-2,  2)).rgb;
                float3 j = tex2D(_MainTex, i.uv + d * float2( 0,  2)).rgb;
                float3 k = tex2D(_MainTex, i.uv + d * float2( 2,  2)).rgb;
                float3 l = tex2D(_MainTex, i.uv + d * float2(-1, -1)).rgb;
                float3 m = tex2D(_MainTex, i.uv + d * float2( 1, -1)).rgb;
                float3 n = tex2D(_MainTex, i.uv + d * float2(-1,  1)).rgb;
                float3 o = tex2D(_MainTex, i.uv + d * float2( 1,  1)).rgb;

                float3 result = (l + m + n + o) * 0.125
                    + (a + c + h + k) * 0.03125
                    + (b + e + g + j) * 0.0625
                    + f * 0.125;
                return fixed4(result, 1.0);
            }
            ENDCG
        }

        // ---- Pass 2: tent upsample (additive) ----------------
        Pass
        {
            Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragUp

            float _SampleScale;

            fixed4 fragUp(v2f i) : SV_Target
            {
                float2 d = _TexelSize.xy * _SampleScale;
                float3 result = tex2D(_MainTex, i.uv + d * float2(-1, -1)).rgb
                    + tex2D(_MainTex, i.uv + d * float2( 0, -1)).rgb * 2.0
                    + tex2D(_MainTex, i.uv + d * float2( 1, -1)).rgb
                    + tex2D(_MainTex, i.uv + d * float2(-1,  0)).rgb * 2.0
                    + tex2D(_MainTex, i.uv).rgb * 4.0
                    + tex2D(_MainTex, i.uv + d * float2( 1,  0)).rgb * 2.0
                    + tex2D(_MainTex, i.uv + d * float2(-1,  1)).rgb
                    + tex2D(_MainTex, i.uv + d * float2( 0,  1)).rgb * 2.0
                    + tex2D(_MainTex, i.uv + d * float2( 1,  1)).rgb;
                return fixed4(result * (1.0 / 16.0), 1.0);
            }
            ENDCG
        }

        // ---- Pass 3: composite + grade -----------------------
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragComposite

            sampler2D _BloomTex;
            sampler2D _ShaftTex;
            sampler2D _AoTex;
            float _AoIntensity;
            float _ShaftIntensity;
            float _BloomIntensity;
            float _Exposure;
            float _Saturation;
            float _Contrast;
            float _Vignette;
            float _IsLinear;  // 1 = linear color space project
            float _Fxaa;      // 0/1

            float3 AcesFilmic(float3 x)
            {
                // Narkowicz fitted ACES approximation.
                return clamp((x * (2.51 * x + 0.03))
                    / (x * (2.43 * x + 0.59) + 0.14), 0.0, 1.0);
            }

            float3 SampleScene(float2 uv)
            {
                float3 c = tex2D(_MainTex, uv).rgb;
                // Gamma-space projects hand us display-referred
                // values; lift them to linear so the same grade
                // works, and convert back at the end.
                if (_IsLinear < 0.5) c = pow(max(c, 0.0), 2.2);
                return c;
            }

            fixed4 fragComposite(v2f i) : SV_Target
            {
                float2 uv = i.uv;
                float3 scene = SampleScene(uv);

                // Light FXAA: MSAA cannot be relied on once an
                // image effect owns the camera target, so blend
                // along luma edges ourselves. Subtle by design.
                if (_Fxaa > 0.5)
                {
                    float2 d = _TexelSize.xy;
                    float lC = Luminance(scene);
                    float lNW = Luminance(SampleScene(uv + d * float2(-1, -1)));
                    float lNE = Luminance(SampleScene(uv + d * float2( 1, -1)));
                    float lSW = Luminance(SampleScene(uv + d * float2(-1,  1)));
                    float lSE = Luminance(SampleScene(uv + d * float2( 1,  1)));
                    float lMin = min(lC, min(min(lNW, lNE), min(lSW, lSE)));
                    float lMax = max(lC, max(max(lNW, lNE), max(lSW, lSE)));
                    float range = lMax - lMin;
                    if (range > max(0.04, lMax * 0.10))
                    {
                        float2 dir;
                        dir.x = -((lNW + lNE) - (lSW + lSE));
                        dir.y = ((lNW + lSW) - (lNE + lSE));
                        float dirReduce = max(
                            (lNW + lNE + lSW + lSE) * 0.03125, 0.0078125);
                        float rcp = 1.0 / (min(abs(dir.x), abs(dir.y))
                            + dirReduce);
                        dir = clamp(dir * rcp, -8.0, 8.0) * d;
                        float3 rgbA = 0.5 * (
                            SampleScene(uv + dir * (1.0 / 3.0 - 0.5))
                            + SampleScene(uv + dir * (2.0 / 3.0 - 0.5)));
                        float3 rgbB = rgbA * 0.5 + 0.25 * (
                            SampleScene(uv + dir * -0.5)
                            + SampleScene(uv + dir * 0.5));
                        float lB = Luminance(rgbB);
                        scene = (lB < lMin || lB > lMax) ? rgbA : rgbB;
                    }
                }

                // SSAO contact shadows (v0.1.12): multiply the
                // scene before bloom/rays are added so emissive
                // glow is not occluded.
                float ao = tex2D(_AoTex, uv).r;
                scene *= lerp(1.0, ao, _AoIntensity);

                float3 bloom = tex2D(_BloomTex, uv).rgb;
                if (_IsLinear < 0.5)
                    bloom = pow(max(bloom, 0.0), 2.2);

                float3 shafts = tex2D(_ShaftTex, uv).rgb;
                float3 color = scene + bloom * _BloomIntensity
                    + shafts * _ShaftIntensity;

                // Subtle warm film tint, then ACES.
                color *= float3(1.02, 1.0, 0.97) * _Exposure;
                color = AcesFilmic(color);

                // Contrast + saturation in display space.
                color = (color - 0.5) * _Contrast + 0.5;
                float grey = Luminance(color);
                color = lerp(float3(grey, grey, grey), color,
                    _Saturation);

                // Shadow lift + split toning (v0.1.12): pure
                // black becomes dark slate-blue (#101824 family),
                // shadows lean cool, highlights lean warm — the
                // warm-lantern / cool-shadow cinematic contrast.
                float lum = Luminance(color);
                float shadowW = (1.0 - lum) * (1.0 - lum);
                color += shadowW * float3(0.012, 0.022, 0.042);
                color += lum * lum * float3(0.020, 0.008, -0.012);

                // Vignette.
                float2 vuv = uv * 2.0 - 1.0;
                float vig = 1.0 - _Vignette * dot(vuv, vuv) * 0.5;
                color *= clamp(vig, 0.0, 1.0);

                color = clamp(color, 0.0, 1.0);
                if (_IsLinear < 0.5)
                    color = pow(color, 1.0 / 2.2);
                return fixed4(color, 1.0);
            }
            ENDCG
        }
        // ---- Pass 4: god rays (v0.1.11) ----------------------
        // Screen-space volumetric light scattering: each pixel
        // marches toward the sun's screen position accumulating
        // only bright (sky/sun) samples; dark rock contributes
        // nothing, so the crack edges carve real rays out of
        // the light coming through them.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragShafts

            float4 _SunScreenPos; // xy = sun uv
            float4 _SunColor;
            // x = samples, y = density, z = decay, w = exposure
            float4 _ShaftParams;

            float3 OcclusionSample(float2 uv)
            {
                float3 c = tex2D(_MainTex, uv).rgb;
                float lum = Luminance(c);
                // v0.1.12: threshold raised well above lamp/
                // sconce/fire luminance (their dotted streaks
                // were the v0.1.11 artifact) — only sky through
                // the crack and the sun disc pass; everything
                // else occludes.
                float mask = smoothstep(1.05, 1.90, lum);
                return min(c, 1.2) * mask;
            }

            // Interleaved gradient noise for sample jitter.
            float ShaftJitter(float2 pixel)
            {
                return frac(52.9829189
                    * frac(dot(pixel,
                        float2(0.06711056, 0.00583715))));
            }

            fixed4 fragShafts(v2f i) : SV_Target
            {
                float2 delta = (i.uv - _SunScreenPos.xy)
                    * (_ShaftParams.y / _ShaftParams.x);
                // v0.1.12: jitter the march start by up to one
                // step per pixel — kills the dotted-circle
                // banding the fixed steps produced.
                float2 pos = i.uv - delta
                    * ShaftJitter(i.uv * _TexelSize.zw);
                float illumination = 1.0;
                float3 accum = float3(0.0, 0.0, 0.0);
                // Constant bound for D3D11; uniform breaks early
                // on lower F2 tiers.
                for (int s = 0; s < 64; s++)
                {
                    if (s >= (int)_ShaftParams.x) break;
                    pos -= delta;
                    accum += OcclusionSample(pos)
                        * illumination;
                    illumination *= _ShaftParams.z;
                }
                accum *= _ShaftParams.w / _ShaftParams.x
                    * 24.0;
                return fixed4(accum * _SunColor.rgb, 1.0);
            }
            ENDCG
        }

        // ---- Pass 5: SSAO (v0.1.12) ---------------------------
        // Half-res screen-space ambient occlusion from the depth
        // texture. View position is reconstructed from linear
        // eye depth + a pinhole ray (camera looks down +Z in
        // this reconstruction); the normal comes from screen
        // derivatives of that position. Hemisphere kernel
        // directions are hash-generated per sample and rotated
        // per pixel by interleaved gradient noise, then a blur
        // pass (6) smooths the result. Sky (far depth) is
        // unoccluded. Contact shadows under rocks/crates/props
        // so nothing floats.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragAo
            #pragma target 3.0

            sampler2D _CameraDepthTexture;
            // x tanHalfFov, y aspect, z radius (m), w samples
            float4 _AoParams;
            // x far plane, y bias (m)
            float4 _AoParams2;

            float AoHash(float n)
            {
                return frac(sin(n) * 43758.5453);
            }

            float3 ViewPos(float2 uv)
            {
                float depth = LinearEyeDepth(
                    tex2D(_CameraDepthTexture, uv).r);
                float2 ndc = uv * 2.0 - 1.0;
                // Note: Blit uv origin matches the depth texture
                // sampling convention used by Unity image effects
                // on D3D/Metal via _MainTex; depth is sampled
                // with the same uv.
                return float3(
                    ndc.x * _AoParams.x * _AoParams.y,
                    ndc.y * _AoParams.x,
                    1.0) * depth;
            }

            fixed4 fragAo(v2f i) : SV_Target
            {
                float3 pos = ViewPos(i.uv);
                if (pos.z > _AoParams2.x * 0.98)
                    return fixed4(1.0, 1.0, 1.0, 1.0);
                float3 dx = ddx(pos);
                float3 dy = ddy(pos);
                float3 normal = normalize(cross(dx, dy));
                // Face the camera (view dir is +Z here).
                if (normal.z > 0.0) normal = -normal;

                float jitter = frac(52.9829189
                    * frac(dot(i.uv * _TexelSize.zw,
                        float2(0.06711056, 0.00583715))));
                float occlusion = 0.0;
                for (int s = 0; s < 20; s++)
                {
                    if (s >= (int)_AoParams.w) break;
                    float h1 = AoHash(s * 12.9898 + jitter * 78.233);
                    float h2 = AoHash(s * 26.651 + jitter * 41.7);
                    float h3 = AoHash(s * 5.398 + jitter * 19.19);
                    // Random direction, biased toward the normal
                    // hemisphere; nearer samples weigh more.
                    float3 dir = normalize(float3(
                        h1 * 2.0 - 1.0, h2 * 2.0 - 1.0,
                        h3 * 2.0 - 1.0));
                    if (dot(dir, normal) < 0.0) dir = -dir;
                    float scale = lerp(0.15, 1.0,
                        (float)s / max(_AoParams.w, 1.0));
                    float3 samplePos = pos
                        + dir * _AoParams.z * scale;
                    // Project back to uv.
                    float2 sampleUv = float2(
                        samplePos.x / (samplePos.z
                            * _AoParams.x * _AoParams.y),
                        samplePos.y / (samplePos.z
                            * _AoParams.x)) * 0.5 + 0.5;
                    if (sampleUv.x < 0.0 || sampleUv.x > 1.0
                        || sampleUv.y < 0.0 || sampleUv.y > 1.0)
                        continue;
                    float sampleDepth = LinearEyeDepth(tex2D(
                        _CameraDepthTexture, sampleUv).r);
                    float rangeCheck = smoothstep(0.0, 1.0,
                        _AoParams.z
                        / max(abs(pos.z - sampleDepth), 0.001));
                    occlusion += (sampleDepth
                        < samplePos.z - _AoParams2.y
                        ? 1.0 : 0.0) * rangeCheck;
                }
                float ao = 1.0 - occlusion / max(_AoParams.w, 1.0);
                return fixed4(ao, ao, ao, 1.0);
            }
            ENDCG
        }

        // ---- Pass 6: SSAO blur --------------------------------
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragAoBlur

            fixed4 fragAoBlur(v2f i) : SV_Target
            {
                float2 d = _TexelSize.xy;
                float ao = tex2D(_MainTex, i.uv).r * 0.4
                    + tex2D(_MainTex, i.uv + d * float2(1, 0)).r * 0.15
                    + tex2D(_MainTex, i.uv - d * float2(1, 0)).r * 0.15
                    + tex2D(_MainTex, i.uv + d * float2(0, 1)).r * 0.15
                    + tex2D(_MainTex, i.uv - d * float2(0, 1)).r * 0.15;
                return fixed4(ao, ao, ao, 1.0);
            }
            ENDCG
        }
    }
    Fallback Off
}
