Shader "StarPawn/Rock"
{
    Properties { _Color ("Stone", Color) = (1,1,1,1) }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        CGPROGRAM
        #pragma surface surf Standard fullforwardshadows vertex:vert
        #pragma target 3.0
        fixed4 _Color;
        struct Input { float3 localPos; float4 color : COLOR; };
        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input,o);
            o.localPos = v.vertex.xyz;
            o.color = v.color;
        }
        // Continuous object-space grain, independent of UV seams and camera position.
        float hashRock(float3 p)
        {
            p = frac(p * float3(.1031,.11369,.13787));
            p += dot(p,p.yzx + 19.19);
            return frac((p.x+p.y)*p.z);
        }
        float stone(float3 p)
        {
            float3 i=floor(p), f=frac(p);
            f=f*f*(3-2*f);
            float3 x=float3(1,0,0), y=x.zxy, z=x.yzx;
            return lerp(lerp(lerp(hashRock(i),hashRock(i+x),f.x),
                lerp(hashRock(i+y),hashRock(i+y+x),f.x),f.y),
                lerp(lerp(hashRock(i+z),hashRock(i+x+z),f.x),
                lerp(hashRock(i+y+z),hashRock(i+x+y+z),f.x),f.y),f.z);
        }
        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            float3 p=IN.localPos;
            float coarse=stone(p*9);
            float grain=stone(p*47)*.6+stone(p*155)*.4;
            grain=lerp(grain,.5,saturate(length(fwidth(p))*55));
            float seam=1-smoothstep(.01,.065,abs(coarse+.14*grain-.5));
            o.Albedo=_Color.rgb*IN.color.rgb*(.49+.50*coarse+.58*grain-.22*seam);
            o.Metallic=.035;
            o.Smoothness=.10+.18*grain;
            o.Occlusion=saturate(IN.color.r);
        }
        ENDCG
    }
    FallBack "Standard"
}
