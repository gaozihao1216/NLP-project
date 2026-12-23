// 程序化星空背景使用的全景天空盒着色器。
// 与 StarfieldBuilder 的经纬投影约定一致：u 由方位角决定，v 由高度角决定。
Shader "StarPawn/SkyboxPanoramic"
{
    Properties
    {
        _MainTex ("Panorama", 2D) = "black" {}
        _Exposure ("Exposure", Float) = 1
    }

    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off
        ZWrite Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float _Exposure;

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

            fixed4 frag(v2f i) : SV_Target
            {
                float3 p = normalize(i.dir);
                float horizontal = sqrt(p.x * p.x + p.z * p.z);
                float u = 0.5 - atan2(p.z, p.x) / (2.0 * UNITY_PI);
                float v = 0.5 + atan2(p.y, max(horizontal, 1e-5)) / UNITY_PI;
                fixed3 col = tex2D(_MainTex, float2(u, v)).rgb * _Exposure;
                return fixed4(col, 1);
            }
            ENDCG
        }
    }
    Fallback Off
}
