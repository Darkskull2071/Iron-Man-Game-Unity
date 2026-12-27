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
    //       tonemap, saturation/contrast, vignette, light FXAA;
    //       camera motion blur (v0.1.14) also lives here: when
    //       _MotionParams.z > 0 the scene sample becomes a few
    //       taps along the rotation-delta vector, replacing
    //       FXAA for that frame (blur supersedes it)
    //   4 = god rays (v0.1.11): bright-pass occlusion mask +
    //       radial blur toward the sun screen position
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
            float _ShaftIntensity;
            float _BloomIntensity;
            float _Exposure;
            float _Saturation;
            float _Contrast;
            float _Vignette;
            float _IsLinear;  // 1 = linear color space project
            float _Fxaa;      // 0/1
            // xy = motion-blur vector in UV (full length,
            // taps are centred on the pixel), z = tap count
            // (0 = off: normal sample + FXAA path), w unused
            float4 _MotionParams;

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
                float3 scene = float3(0.0, 0.0, 0.0);

                // Camera motion blur (v0.1.14): average taps
                // along the rotation-delta vector, centred on
                // the pixel so there is no directional lag.
                // Triangular weights soften tap banding.
                // Bloom and god rays below stay single-sample:
                // both are already low-frequency, and blurring
                // them too would cost taps for no visible gain.
                if (_MotionParams.z > 0.5)
                {
                    int taps = (int)_MotionParams.z;
                    float3 accum = float3(0.0, 0.0, 0.0);
                    float weightSum = 0.0;
                    // Constant bound for D3D11, matching the
                    // god-ray loop; the uniform breaks early
                    // (6 taps Medium, 10 High).
                    for (int s = 0; s < 12; s++)
                    {
                        if (s >= taps) break;
                        float t = (float)s
                            / max((float)taps - 1.0, 1.0) - 0.5;
                        float wgt = 1.0 - abs(t);
                        accum += SampleScene(
                            uv + _MotionParams.xy * t) * wgt;
                        weightSum += wgt;
                    }
                    scene = accum / max(weightSum, 0.0001);
                }
                else
                {
                scene = SampleScene(uv);

                // Light FXAA: MSAA cannot be relied on once an
                // image effect owns the camera target, so blend
                // along luma edges ourselves. Subtle by design.
                // Skipped while motion blur is active (above).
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
                } // end no-motion-blur path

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
                // 4-tap average kills the dotted-circle
                // artifacts small bright bulbs used to stamp
                // into the ray mask (v0.1.13).
                float2 d = _TexelSize.xy * 1.5;
                float3 c = tex2D(_MainTex, uv + d * float2(-1, -1)).rgb
                    + tex2D(_MainTex, uv + d * float2( 1, -1)).rgb
                    + tex2D(_MainTex, uv + d * float2(-1,  1)).rgb
                    + tex2D(_MainTex, uv + d * float2( 1,  1)).rgb;
                c *= 0.25;
                float lum = Luminance(c);
                // Only real daylight passes: sky/sun through
                // the crack is far brighter than any lamp,
                // sconce bulb, forge or reactor glow, so the
                // threshold sits above all of them and lamps
                // no longer streak dotted halos.
                float mask = smoothstep(2.0, 3.4, lum);
                return min(c, 2.5) * mask;
            }

            fixed4 fragShafts(v2f i) : SV_Target
            {
                float2 delta = (i.uv - _SunScreenPos.xy)
                    * (_ShaftParams.y / _ShaftParams.x);
                float2 pos = i.uv;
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
    }
    Fallback Off
}
