Shader "IronMan/ForgeFireHDRP"
{
    // GPU forge fire, HDRP edition (v0.1.18): same compute sim
    // (ForgeFire.compute) and same procedural flame sprite as the
    // built-in ForgeFire.shader, but written as an HDRP ForwardOnly
    // transparent pass so the GPU particles run under HDRP instead
    // of standing down for the CPU ParticleSystem fire.
    //
    // Camera axes and time arrive as uniforms from GpuForgeFire
    // (no reliance on matrix/time macros beyond the documented
    // HDRP TransformWorldToHClip helper).
    //
    // STRUCT LAYOUT CONTRACT — must match ForgeFire.compute and
    // GpuForgeFire.Particle in C# exactly (48 bytes):
    //   float3 position, float life, float3 velocity,
    //   float maxLife, float seed, float size, float kind,
    //   float pad.
    Properties
    {
        _Intensity ("Intensity", Range(0, 6)) = 2.2
    }
    SubShader
    {
        Tags
        {
            "RenderPipeline" = "HDRenderPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
        }
        Blend One One
        ZWrite Off
        ZTest LEqual
        Cull Off

        Pass
        {
            Name "ForwardOnly"
            Tags { "LightMode" = "ForwardOnly" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.high-definition/Runtime/ShaderLibrary/ShaderVariables.hlsl"

            struct Particle
            {
                float3 position;
                float life;
                float3 velocity;
                float maxLife;
                float seed;
                float size;
                float kind;
                float pad;
            };

            StructuredBuffer<Particle> _Particles;
            float _Intensity;
            float _FireTime;
            float3 _CamRight;
            float3 _CamUp;

            struct Attributes
            {
                float3 positionOS : POSITION; // unit quad, +-0.5
                float2 uv : TEXCOORD0;
                uint instanceId : SV_InstanceID;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : TEXCOORD1;
                float seed : TEXCOORD2;
                float kind : TEXCOORD3;
            };

            Varyings vert(Attributes v)
            {
                Particle p = _Particles[v.instanceId];
                float t = saturate(1.0 - p.life / p.maxLife);

                float size;
                float stretch;
                float lift;
                float4 color;
                if (p.kind > 0.5)
                {
                    // Ember: small, shrinks, hard flicker.
                    size = p.size * (1.0 - 0.6 * t);
                    stretch = 1.0;
                    lift = 0.0;
                    float flicker = 0.65 + 0.35 * sin(
                        _FireTime * 31.0 + p.seed * 83.0);
                    float fade = smoothstep(0.0, 0.08, t)
                        * (1.0 - smoothstep(0.7, 1.0, t));
                    color = float4(
                        float3(1.0, 0.60, 0.16) * 1.9 * flicker,
                        fade);
                }
                else
                {
                    // Flame tongue: grows fast, narrows as it
                    // dies, stretched vertically, base anchored.
                    // Ramp tuned in v0.1.11 (orange/red dominate,
                    // pale yellow only at the base); _Intensity
                    // scales it for HDRP exposure + bloom 1.1.
                    float grow = smoothstep(0.0, 0.16, t);
                    float shrink = 1.0
                        - 0.72 * smoothstep(0.5, 1.0, t);
                    size = p.size * grow * shrink;
                    stretch = 1.55;
                    lift = size * 0.45;
                    float3 hot = float3(1.0, 0.72, 0.28) * 1.55;
                    float3 mid = float3(1.0, 0.38, 0.06) * 1.15;
                    float3 cool = float3(0.52, 0.07, 0.01) * 0.75;
                    float3 rgb = lerp(hot, mid,
                        smoothstep(0.02, 0.28, t));
                    rgb = lerp(rgb, cool,
                        smoothstep(0.35, 1.0, t));
                    float fade = smoothstep(0.0, 0.10, t)
                        * (1.0 - smoothstep(0.55, 1.0, t));
                    color = float4(rgb, fade);
                }

                float3 worldPos = p.position
                    + _CamRight * (v.positionOS.x * size)
                    + _CamUp * (v.positionOS.y * size * stretch
                        + lift);

                Varyings o;
                o.positionCS = TransformWorldToHClip(worldPos);
                o.uv = v.uv;
                o.color = color;
                o.seed = p.seed;
                o.kind = p.kind;
                return o;
            }

            float Hash21(float2 p)
            {
                p = frac(p * float2(234.34, 435.345));
                p += dot(p, p + 34.23);
                return frac(p.x * p.y);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash21(i);
                float b = Hash21(i + float2(1.0, 0.0));
                float c = Hash21(i + float2(0.0, 1.0));
                float d = Hash21(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            float4 frag(Varyings i) : SV_Target
            {
                float2 p = i.uv * 2.0 - 1.0;
                float alpha;
                if (i.kind > 0.5)
                {
                    alpha = smoothstep(1.0, 0.05, length(p));
                }
                else
                {
                    float2 q = p;
                    q.x *= 1.0 + max(p.y, 0.0) * 0.95;
                    float d = length(float2(q.x, q.y * 0.80 + 0.14));
                    float body = smoothstep(1.0, 0.12, d);
                    float noise = ValueNoise(
                        i.uv * float2(5.0, 7.0)
                        + float2(i.seed * 37.0,
                            i.seed * 17.0 - _FireTime * 2.6));
                    float erode = 0.38 + 0.62 * noise;
                    alpha = body * body * body * erode;
                }
                float a = alpha * i.color.a * _Intensity;
                clip(a - 0.004); // no faint quad edges
                return float4(i.color.rgb * a, a);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
