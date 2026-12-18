// The dark look's material for the KayKit palette atlases (Phazeless.Looks.DarkMaterials).
// The atlases are flat swatches of bright, saturated colour: this grades them toward a grim
// dungeon as they are drawn: less saturation (teal and green much less, red toward dried brown),
// darker, edges darker, and on what does not move (stone, wood) a world-space noise of grime
// and wear. Grey-blue swatches (the packs' steel) become dull steel: dark albedo, a grey
// specular that catches the torches. Warm, saturated swatches can glow (_Fire), for flames.
Shader "Phazeless/Grim"
{
    Properties
    {
        _MainTex ("Atlas", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Saturation ("Saturation", Range(0,1)) = 0.5
        _Darken ("Brightness", Range(0,1.5)) = 0.75
        _Metal ("Steel from grey swatches", Range(0,1)) = 0
        _MetalMax ("Brightest grey that is steel (above: bone, cloth)", Range(0,1)) = 0.72
        _Noise ("World grime noise", Range(0,1)) = 0
        _NoiseScale ("Grime noise scale", Float) = 1.3
        _Edge ("Edge darkening", Range(0,1)) = 0.4
        _Low ("Grime near the floor", Range(0,1)) = 0
        _Fire ("Glow of warm swatches", Range(0,8)) = 0
        _Smooth ("Smoothness", Range(0,1)) = 0.12
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 200

        CGPROGRAM
        #pragma surface surf StandardSpecular fullforwardshadows
        #pragma target 3.0

        sampler2D _MainTex;
        fixed4 _Color;
        half _Saturation, _Darken, _Metal, _MetalMax, _Noise, _NoiseScale, _Edge, _Low, _Fire, _Smooth;

        struct Input
        {
            float2 uv_MainTex;
            float3 worldPos;
            float3 worldNormal;
            float3 viewDir;
        };

        float hash3(float3 p)
        {
            p = frac(p * 0.3183099 + 0.1);
            p *= 17.0;
            return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
        }

        float noise3(float3 x)
        {
            float3 i = floor(x);
            float3 f = frac(x);
            f = f * f * (3.0 - 2.0 * f);
            return lerp(lerp(lerp(hash3(i + float3(0,0,0)), hash3(i + float3(1,0,0)), f.x),
                             lerp(hash3(i + float3(0,1,0)), hash3(i + float3(1,1,0)), f.x), f.y),
                        lerp(lerp(hash3(i + float3(0,0,1)), hash3(i + float3(1,0,1)), f.x),
                             lerp(hash3(i + float3(0,1,1)), hash3(i + float3(1,1,1)), f.x), f.y), f.z);
        }

        float fbm(float3 p)
        {
            return noise3(p) * 0.55 + noise3(p * 2.7 + 13.1) * 0.3 + noise3(p * 7.9 + 41.7) * 0.15;
        }

        void surf (Input IN, inout SurfaceOutputStandardSpecular o)
        {
            float3 c = tex2D(_MainTex, IN.uv_MainTex).rgb * _Color.rgb;
            float mx = max(c.r, max(c.g, c.b)), mn = min(c.r, min(c.g, c.b));
            float sat = mx > 1e-4 ? (mx - mn) / mx : 0;
            float luma = dot(c, float3(0.299, 0.587, 0.114));

            // Flames: warm, bright, saturated swatches (before they are graded down).
            float warm = saturate((c.r - c.b) * 2.0) * saturate((sat - 0.45) * 4.0) * saturate((mx - 0.6) * 4.0) * step(c.b, c.g + 0.05);

            // Hue-selective grade: teal and green go nearly grey-green, red and magenta toward dried brown.
            float greenish = saturate((c.g - c.r) * 3.0) * saturate((c.g + c.b - 2.0 * c.r) * 2.0);
            float reddish = saturate((c.r - max(c.g, c.b)) * 2.5);
            float s = _Saturation * (1.0 - 0.65 * greenish);
            float3 g = lerp(luma.xxx, c, s);
            float3 dried = luma * float3(1.05, 0.78, 0.62);
            g = lerp(g, dried, reddish * 0.55);
            g *= _Darken;

            // Steel: grey (a hint of blue allowed), neither black nor bone-white.
            float grey = 1.0 - saturate((sat - 0.06) * 8.0);
            float blueish = saturate((c.b - c.r + 0.03) * 12.0);
            float mid = saturate((luma - 0.12) * 6.0) * (1.0 - saturate((luma - _MetalMax) * 8.0));
            float steel = _Metal * grey * mid * lerp(0.6, 1.0, blueish);

            // Grime: world noise on what stands still, darker near the floor on upright faces.
            float3 n = normalize(IN.worldNormal);
            float grime = 1.0;
            if (_Noise > 0)
            {
                float big = fbm(IN.worldPos * _NoiseScale);
                float fine = noise3(IN.worldPos * _NoiseScale * 9.0);
                grime = lerp(1.0, (0.55 + 0.6 * big) * (0.85 + 0.25 * fine), _Noise);
            }
            float upright = 1.0 - abs(n.y);
            grime *= lerp(1.0, lerp(0.55, 1.0, saturate(IN.worldPos.y / 1.4)), _Low * upright);

            // Edges and faces turned away from the eye darker: rounder, dirtier.
            float facing = saturate(dot(normalize(IN.viewDir), n));
            float edge = lerp(1.0, lerp(0.55, 1.0, facing), _Edge);

            float3 albedo = g * grime * edge;
            o.Albedo = lerp(albedo, albedo * 0.5, steel);
            o.Specular = lerp(float3(0.035, 0.035, 0.035), (luma * 0.6 + 0.12) * float3(0.92, 0.95, 1.0) * grime, steel);
            o.Smoothness = lerp(_Smooth, 0.55, steel) * lerp(0.7, 1.0, grime);
            o.Emission = c * warm * _Fire;
            o.Alpha = 1;
        }
        ENDCG
    }
    FallBack "Legacy Shaders/VertexLit"
}
