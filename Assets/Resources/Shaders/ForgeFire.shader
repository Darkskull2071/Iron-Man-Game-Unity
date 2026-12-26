Shader "IronMan/ForgeFire"
{
    // GPU forge fire (v0.1.9): instanced camera-facing billboards
    // reading the particle buffer simulated by ForgeFire.compute.
    // Additive, depth-write off, no fog. The flame sprite is fully
    // procedural (teardrop falloff + value-noise erosion), colour
    // ramps white-yellow -> orange -> deep red over each
    // particle's life, embers (kind 1) render as tiny flickering
    // points. Values above 1 feed the v0.1.7 bloom.
    //
    // STRUCT LAYOUT CONTRACT — must match ForgeFire.compute and
    // GpuForgeFire.Particle in C# exactly (48 bytes):
    //   float3 position, float life, float3 velocity,
    //   float maxLife, float seed, float size, float kind,
    //   float pad.
    Properties
    {
        _Intensity ("Intensity", Range(0, 3)) = 1.0
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }
        Blend One One
        ZWrite Off
        ZTest LEqual
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0
            #include "UnityCG.cginc"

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

            struct appdata
            {
                float4 vertex : POSITION; // unit quad, +-0.5
                float2 uv : TEXCOORD0;
                uint instanceId : SV_InstanceID;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : TEXCOORD1; // rgb premultiplied, a = fade
                float seed : TEXCOORD2;
                float kind : TEXCOORD3;
            };

            v2f vert(appdata v)
            {
                Particle p = _Particles[v.instanceId];
                float t = saturate(1.0 - p.life / p.maxLife);

                float3 camRight = float3(
                    UNITY_MATRIX_V[0][0],
                    UNITY_MATRIX_V[1][0],
                    UNITY_MATRIX_V[2][0]);
                float3 camUp = float3(
                    UNITY_MATRIX_V[0][1],
                    UNITY_MATRIX_V[1][1],
                    UNITY_MATRIX_V[2][1]);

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
                        _Time.y * 31.0 + p.seed * 83.0);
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
                    float grow = smoothstep(0.0, 0.16, t);
                    float shrink = 1.0
                        - 0.72 * smoothstep(0.5, 1.0, t);
                    size = p.size * grow * shrink;
                    stretch = 1.55;
                    lift = size * 0.45;
                    // v0.1.11: cooler ramp — orange/red dominate,
                    // pale yellow only at the very base (t<0.2).
                    // Peak HDR 2.15 -> 1.55 so additive stacking
                    // of thousands of tongues stops clipping to
                    // a white egg under bloom.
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
                    + camRight * (v.vertex.x * size)
                    + camUp * (v.vertex.y * size * stretch + lift);

                v2f o;
                o.pos = mul(UNITY_MATRIX_VP, float4(worldPos, 1.0));
                o.uv = v.uv;
                o.color = color;
                o.seed = p.seed;
                o.kind = p.kind;
                return o;
            }

            // Cheap value noise for flame erosion.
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

            fixed4 frag(v2f i) : SV_Target
            {
                float2 p = i.uv * 2.0 - 1.0;
                float alpha;
                if (i.kind > 0.5)
                {
                    alpha = smoothstep(1.0, 0.05, length(p));
                }
                else
                {
                    // Teardrop: narrow toward the top, round at
                    // the base, eroded by noise scrolling upward
                    // so the edge licks instead of sitting still.
                    float2 q = p;
                    q.x *= 1.0 + max(p.y, 0.0) * 0.95;
                    float d = length(float2(q.x, q.y * 0.80 + 0.14));
                    float body = smoothstep(1.0, 0.12, d);
                    float noise = ValueNoise(
                        i.uv * float2(5.0, 7.0)
                        + float2(i.seed * 37.0,
                            i.seed * 17.0 - _Time.y * 2.6));
                    float erode = 0.38 + 0.62 * noise;
                    alpha = body * body * body * erode;
                }
                float a = alpha * i.color.a * _Intensity;
                // Additive: rgb carries the energy, alpha unused
                // by the blend but kept meaningful for debugging.
                return fixed4(i.color.rgb * a, a);
            }
            ENDCG
        }
    }
    Fallback Off
}
