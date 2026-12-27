Shader "IronMan/LightShaft"
{
    // Crepuscular-ray light shaft (v0.1.6): additive, depth-write
    // off, double-sided. Fades at the silhouette edge (view-facing
    // term), fades in/out along its length (uv.y: 0 = floor end,
    // 1 = roof-crack end), and carries slow animated streaks so
    // the beam reads as separate rays instead of a solid cone.
    // Lives in Resources so code can load it in editor and build.
    Properties
    {
        _Color ("Color", Color) = (1, 0.93, 0.78, 1)
        _Intensity ("Intensity", Range(0, 2)) = 0.35
        _Streaks ("Streak Count", Range(1, 64)) = 18
        _StreakStrength ("Streak Strength", Range(0, 1)) = 0.35
        _Speed ("Shimmer Speed", Range(0, 2)) = 0.25
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }
        Blend One One
        ZWrite Off
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _Color;
            float _Intensity;
            float _Streaks;
            float _StreakStrength;
            float _Speed;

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
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                // Silhouette fade: bright where the shaft surface
                // faces the camera, invisible at its edges, so the
                // cone never shows a hard outline.
                float3 viewDir = normalize(
                    _WorldSpaceCameraPos - i.worldPos);
                float facing = abs(dot(
                    normalize(i.worldNormal), viewDir));
                float edge = pow(facing, 2.4);

                // Length fade: strongest near the crack, dissolving
                // into the floor patch; tiny fade at the very top
                // so it meets the sky plug without a hard rim.
                float along = i.uv.y;
                float lengthFade = smoothstep(0.0, 0.55, along)
                    * (0.35 + 0.65 * along)
                    * (1.0 - 0.55 * smoothstep(0.85, 1.0, along));

                // Slow crepuscular streaks around the shaft,
                // drifting gently downward. Subtle by design.
                float streakPhase = i.uv.x * _Streaks * 6.28318
                    + sin(along * 4.0 - _Time.y * _Speed) * 1.5
                    - _Time.y * _Speed * 0.7;
                float streak = 1.0 - _StreakStrength
                    + _StreakStrength
                    * (0.5 + 0.5 * sin(streakPhase));

                // Gentle breathing so the beam feels alive.
                float breathe = 0.92
                    + 0.08 * sin(_Time.y * 0.35 + along * 2.0);

                float a = _Intensity * edge * lengthFade
                    * streak * breathe;
                return fixed4(_Color.rgb * a, a);
            }
            ENDCG
        }
    }
    Fallback Off
}
