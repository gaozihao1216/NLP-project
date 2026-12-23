// 战斗瞬时特效的唯一着色器：顶点色 × 图集 alpha 的加色混合。
// 由 BattleFx 在运行时 Resources.Load<Shader>("FX/StarPawnFxAdditive") 加载；
// 顶点色 rgb 决定色相、a 决定强度，贴图只提供形状遮罩（白色 + alpha）。
Shader "StarPawn/Fx/Additive"
{
    Properties
    {
        _MainTex ("Atlas", 2D) = "white" {}
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }
        Blend SrcAlpha One
        ZWrite Off
        Cull Off
        Lighting Off
        Fog { Mode Off }

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            sampler2D _MainTex;

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 t = tex2D(_MainTex, i.uv);
                fixed4 c;
                c.rgb = i.color.rgb * t.rgb;
                c.a = i.color.a * t.a;
                return c;
            }
            ENDCG
        }
    }
    Fallback Off
}
