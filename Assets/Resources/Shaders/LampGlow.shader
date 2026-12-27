Shader "IronMan/LampGlow"
{
    // Lamp FX (v0.1.22): one additive shader for the three
    // fake-volumetric pieces of a lamp unit.
    //   _Shape 0 = glow sprite (radial falloff on a quad)
    //   _Shape 1 = volumetric cone (uv.y 1 at bulb, 0 at base,
    //              silhouette edge fade like LightShaft)
    //   _Shape 2 = floor pool disc (radial falloff, uv centred)
    // Soft depth fade against the camera depth texture so
    // cones/glows dissolve into rock instead of clipping with
    // a hard line. No fog: CPU distance/quality culling and
    // per-lamp intensity drive visibility.
    Properties
    {
        _Color ("Color", Color) = (1, 0.78, 0.52, 1)
        _Intensity ("Intensity", Range(0, 2)) = 0.4
        _Shape ("Shape", Range(0, 2)) = 0
        _DepthFade ("Depth Fade", Range(0.01, 2)) = 0.35
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }
        Blend One One
        ZWrite Off
        Cull Off
        Fog { Mode Off }

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _Color;
            float _Intensity;
            float _Shape;
            float _DepthFade;
            sampler2D _CameraDepthTexture;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                float4 screenPos : TEXCOORD3;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.screenPos = ComputeScreenPos(o.pos);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float shapeFade;
                if (_Shape < 0.5)
                {
                    // Glow sprite: tight hot core, wide halo.
                    float r = length(i.uv - 0.5) * 2.0;
                    float core = pow(saturate(1.0 - r), 3.0);
                    float halo = pow(saturate(1.0 - r), 1.4);
                    shapeFade = core * 0.85 + halo * 0.35;
                }
                else if (_Shape < 1.5)
                {
                    // Cone: brightest at the bulb, dissolving
                    // toward the base; silhouette edge fade so
                    // the cone never shows a hard outline.
                    float3 viewDir = normalize(
                        _WorldSpaceCameraPos - i.worldPos);
                    float facing = abs(dot(
                        normalize(i.worldNormal), viewDir));
                    float edge = pow(facing, 1.8);
                    float along = i.uv.y;
                    float lengthFade = pow(along, 1.6)
                        * (0.25 + 0.75 * along);
                    shapeFade = edge * lengthFade;
                }
                else
                {
                    // Floor pool: soft radial pool, brighter
                    // centre where the spot lands.
                    float r = length(i.uv - 0.5) * 2.0;
                    shapeFade = pow(saturate(1.0 - r), 1.7)
                        * 0.8 + pow(saturate(1.0 - r), 4.0) * 0.45;
                }

                // Soft particles-style depth fade.
                float sceneZ = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_PROJ(
                    _CameraDepthTexture, UNITY_PROJ_COORD(i.screenPos)));
                float fragZ = i.screenPos.w;
                float depthFade = saturate(
                    (sceneZ - fragZ) / max(_DepthFade, 0.01));

                float a = _Intensity * shapeFade * depthFade;
                return fixed4(_Color.rgb * a, a);
            }
            ENDCG
        }
    }
    Fallback Off
}
