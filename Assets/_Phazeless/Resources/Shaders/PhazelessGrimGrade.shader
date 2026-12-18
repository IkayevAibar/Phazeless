// The dark look's camera grade (Phazeless.Looks.GrimGrade), for the built-in render pipeline,
// which has no post-processing of its own without a package. The camera renders in HDR; this
// blooms only what is brighter than white (flames, glowing hazards), tone-maps (ACES fit),
// takes saturation down, tints shadows cold and highlights warm, darkens the edges of the
// screen and adds a light grain.
Shader "Hidden/Phazeless/GrimGrade"
{
    Properties
    {
        _MainTex ("", 2D) = "black" {}
        _Bloom ("", 2D) = "black" {}
    }
    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex, _Bloom;
    float4 _MainTex_TexelSize;
    float _Threshold, _BloomAmount, _Exposure, _Saturation, _Contrast, _Vignette, _Grain, _Seed;
    float4 _Shadows, _Highlights;

    struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

    v2f vert(appdata_img v)
    {
        v2f o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = v.texcoord;
        return o;
    }

    half3 Box(float2 uv, float d)
    {
        float4 o = _MainTex_TexelSize.xyxy * float4(-d, -d, d, d);
        return (tex2D(_MainTex, uv + o.xy).rgb + tex2D(_MainTex, uv + o.zy).rgb + tex2D(_MainTex, uv + o.xw).rgb + tex2D(_MainTex, uv + o.zw).rgb) * 0.25;
    }

    // Only what is above the threshold, softly.
    half4 FragPrefilter(v2f i) : SV_Target
    {
        half3 c = Box(i.uv, 1);
        half b = max(c.r, max(c.g, c.b));
        half k = saturate((b - _Threshold) / max(b, 1e-4));
        return half4(c * k, 1);
    }

    half4 FragDown(v2f i) : SV_Target { return half4(Box(i.uv, 1), 1); }
    half4 FragUp(v2f i) : SV_Target { return half4(Box(i.uv, 0.5), 1); }

    half3 Aces(half3 x)
    {
        const half a = 2.51, b = 0.03, c = 2.43, d = 0.59, e = 0.14;
        return saturate((x * (a * x + b)) / (x * (c * x + d) + e));
    }

    float Hash(float2 p) { return frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453); }

    half4 FragFinal(v2f i) : SV_Target
    {
        half3 c = tex2D(_MainTex, i.uv).rgb;
        c += tex2D(_Bloom, i.uv).rgb * _BloomAmount;
        c = Aces(c * _Exposure);
        half luma = dot(c, half3(0.2126, 0.7152, 0.0722));
        c = lerp(luma.xxx, c, _Saturation);
        // Split tone: cold stone in the dark, warm fire in the light.
        half t = smoothstep(0.05, 0.6, luma);
        c *= lerp(_Shadows.rgb, _Highlights.rgb, t);
        c = saturate((c - 0.5) * _Contrast + 0.5);
        // Vignette.
        float2 d = (i.uv - 0.5) * float2(1.0, 0.8);
        c *= 1.0 - _Vignette * smoothstep(0.25, 0.75, dot(d, d) * 2.2);
        // Grain, mostly in the mid-tones.
        half n = Hash(i.uv * _ScreenParams.xy + _Seed) - 0.5;
        c += n * _Grain * (0.4 + luma);
        return half4(max(c, 0), 1);
    }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragPrefilter
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragDown
            ENDCG }
        Pass { Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragUp
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragFinal
            ENDCG }
    }
    FallBack Off
}
