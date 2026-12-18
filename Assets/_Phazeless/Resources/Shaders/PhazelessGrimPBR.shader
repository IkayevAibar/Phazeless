// The dark look's real surfaces (Phazeless.Looks.PolyHaven): Poly Haven's scanned stone, brick,
// planks and rusty iron (CC0; colour, OpenGL normal map, and AO/roughness/metal packed in r/g/b)
// on the KayKit pieces and the Poly Haven props, graded as Phazeless/Grim grades the atlases
// (less saturation, darker, world grime, darker low on walls and at the edges).
//
// The KayKit meshes have atlas UVs, so set A (and B) are projected instead of read by UV:
// triplanar, from the world (walls, floors: what never moves) or from the object (_ObjectSpace 1:
// crates, the brazier: what can be kicked, so the texture stays on it; in metres all the same).
// With _AtlasMix 1 the KayKit atlas under it says what is what: its brown swatches become set A
// (wood), its grey ones set B (iron), warm bright ones glow (flames, _Fire), the rest (cloth,
// candles) keep the atlas's colour graded as Phazeless/Grim would.
// GRIM_UV: a Poly Haven prop (or the knight) with its own UVs reads set A by them instead; _Rust
// then eats its metal in patches fixed to the UVs (so they stay put on a moving body).
Shader "Phazeless/GrimPBR"
{
    Properties
    {
        _MainTex ("KayKit atlas (with _AtlasMix)", 2D) = "white" {}
        _Color ("Tint of set A", Color) = (1,1,1,1)
        _AlbedoA ("A colour", 2D) = "grey" {}
        [Normal] _NormalA ("A normal (GL)", 2D) = "bump" {}
        _ArmA ("A AO/rough/metal", 2D) = "white" {}
        _ScaleA ("A: metres per repeat", Float) = 2
        _ColorB ("Tint of set B", Color) = (1,1,1,1)
        _AlbedoB ("B colour", 2D) = "grey" {}
        [Normal] _NormalB ("B normal (GL)", 2D) = "bump" {}
        _ArmB ("B AO/rough/metal", 2D) = "white" {}
        _ScaleB ("B: metres per repeat", Float) = 1.5
        _BumpScale ("Normal strength", Range(0,2)) = 1
        _AtlasMix ("Atlas decides wood/iron/cloth", Range(0,1)) = 0
        _ObjectSpace ("Project from the object, not the world", Range(0,1)) = 0
        _Saturation ("Saturation", Range(0,1)) = 0.6
        _Darken ("Brightness", Range(0,1.5)) = 0.8
        _Noise ("World grime noise", Range(0,1)) = 0
        _NoiseScale ("Grime noise scale", Float) = 1.1
        _Edge ("Edge darkening", Range(0,1)) = 0.25
        _Low ("Grime near the floor", Range(0,1)) = 0
        _Fire ("Glow of warm atlas swatches", Range(0,8)) = 0
        _Metal ("Metal map strength", Range(0,1)) = 1
        _Rough ("Roughness floor", Range(0,1)) = 0.35
        _AO ("Occlusion strength", Range(0,1)) = 1
        _Rust ("Rust on the metal (GRIM_UV)", Range(0,1)) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "DisableBatching"="True" }
        LOD 300
        Cull [_Cull]

        CGPROGRAM
        #pragma surface surf Standard fullforwardshadows addshadow
        #pragma target 3.5
        #pragma multi_compile_local __ GRIM_UV
        #include "UnityStandardUtils.cginc"

        sampler2D _MainTex, _AlbedoA, _NormalA, _ArmA, _AlbedoB, _NormalB, _ArmB;
        fixed4 _Color, _ColorB;
        half _ScaleA, _ScaleB, _BumpScale, _AtlasMix, _ObjectSpace, _Saturation, _Darken, _Noise, _NoiseScale, _Edge, _Low, _Fire, _Metal, _Rough, _AO, _Rust;

        struct Input
        {
            float2 uv_MainTex;
            float3 worldPos;
            float3 worldNormal;
            INTERNAL_DATA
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

        struct Sample { float3 albedo; float3 normal; float3 arm; };

        // Triplanar in the projection's frame p (metres) with its normal n; the normal comes back in that frame.
        // Whiteout blend of the three tangent-space normals (each projection's own axes).
        Sample Tri(sampler2D A, sampler2D N, sampler2D R, float3 p, float3 n, float scale)
        {
            float3 w = pow(abs(n), 6.0);
            w /= max(w.x + w.y + w.z, 1e-4);
            float2 ux = p.zy / scale, uy = p.xz / scale, uz = p.xy / scale;
            Sample s;
            s.albedo = tex2D(A, ux).rgb * w.x + tex2D(A, uy).rgb * w.y + tex2D(A, uz).rgb * w.z;
            s.arm = tex2D(R, ux).rgb * w.x + tex2D(R, uy).rgb * w.y + tex2D(R, uz).rgb * w.z;
            float3 tx = UnpackScaleNormal(tex2D(N, ux), _BumpScale);
            float3 ty = UnpackScaleNormal(tex2D(N, uy), _BumpScale);
            float3 tz = UnpackScaleNormal(tex2D(N, uz), _BumpScale);
            tx = float3(tx.xy + n.zy, abs(tx.z) * n.x);
            ty = float3(ty.xy + n.xz, abs(ty.z) * n.y);
            tz = float3(tz.xy + n.xy, abs(tz.z) * n.z);
            s.normal = normalize(tx.zyx * w.x + ty.xzy * w.y + tz.xyz * w.z);
            return s;
        }

        void surf (Input IN, inout SurfaceOutputStandard o)
        {
            // The surface's frame: tangent-space axes in the world (for handing the normal back).
            float3 tW = WorldNormalVector(IN, float3(1, 0, 0));
            float3 bW = WorldNormalVector(IN, float3(0, 1, 0));
            float3 nW = normalize(WorldNormalVector(IN, float3(0, 0, 1)));
            float3 worldN;
            float3 albedo, arm;
            float glow = 0;
            float3 glowColour = 0;

#if GRIM_UV
            albedo = tex2D(_AlbedoA, IN.uv_MainTex).rgb * _Color.rgb;
            arm = tex2D(_ArmA, IN.uv_MainTex).rgb;
            float3 tn = UnpackScaleNormal(tex2D(_NormalA, IN.uv_MainTex), _BumpScale);
            worldN = normalize(tn.x * tW + tn.y * bW + tn.z * nW);
            if (_Rust > 0)
            {
                float3 q = float3(IN.uv_MainTex * 23.0, 0.37);
                float r = saturate((fbm(q) - (1.0 - _Rust)) * 4.0) * saturate(arm.b * 1.5 + 0.15);
                albedo = lerp(albedo, float3(0.30, 0.15, 0.07) * (0.55 + 0.8 * noise3(q * 3.1)), r);
                arm.g = lerp(arm.g, 0.92, r);
                arm.b *= 1.0 - r;
            }
#else
            // The projection's frame: the world, or the object in metres (its scale kept, so a stretched crate shows planks of one size).
            float3 p = IN.worldPos, n = nW, scale = 1;
            if (_ObjectSpace > 0.5)
            {
                scale = float3(length(unity_ObjectToWorld._m00_m10_m20), length(unity_ObjectToWorld._m01_m11_m21), length(unity_ObjectToWorld._m02_m12_m22));
                p = mul(unity_WorldToObject, float4(IN.worldPos, 1)).xyz * scale;
                n = normalize(mul(nW, (float3x3)unity_ObjectToWorld) / scale);
            }
            Sample a = Tri(_AlbedoA, _NormalA, _ArmA, p, n, _ScaleA);
            albedo = a.albedo * _Color.rgb;
            arm = a.arm;
            float3 pn = a.normal;

            if (_AtlasMix > 0.5)
            {
                float3 c = tex2D(_MainTex, IN.uv_MainTex).rgb;
                float mx = max(c.r, max(c.g, c.b)), mn = min(c.r, min(c.g, c.b));
                float sat = mx > 1e-4 ? (mx - mn) / mx : 0;
                float luma = dot(c, float3(0.299, 0.587, 0.114));
                float warm = saturate((c.r - c.b) * 2.0) * saturate((sat - 0.45) * 4.0) * saturate((mx - 0.6) * 4.0) * step(c.b, c.g + 0.05);
                float grey = 1.0 - saturate((sat - 0.12) * 6.0);
                float iron = grey * saturate((0.8 - luma) * 6.0);
                // Brown swatches are wood; so are the near-white ones (the torches' handles, planks' ends).
                float pale = grey * saturate((luma - 0.8) * 6.0);
                float wood = saturate(saturate((c.r - c.b) * 5.0) * saturate((c.g - c.b) * 6.0) * (1.0 - warm) * (1.0 - iron) * saturate((0.75 - sat) * 4.0) + pale);
                float keep = saturate(1.0 - iron - wood);
                Sample b = Tri(_AlbedoB, _NormalB, _ArmB, p, n, _ScaleB);
                // What keeps the atlas: its colour, graded as Phazeless/Grim does, flat.
                float reddish = saturate((c.r - max(c.g, c.b)) * 2.5);
                float3 atlas = lerp(luma.xxx, c, 0.5);
                atlas = lerp(atlas, luma * float3(1.05, 0.78, 0.62), reddish * 0.55) * 0.75;
                albedo = albedo * wood + b.albedo * _ColorB.rgb * iron + atlas * keep;
                arm = a.arm * wood + b.arm * iron + float3(1, 0.85, 0) * keep;
                pn = normalize(a.normal * wood + b.normal * iron + n * keep);
                glow = warm * _Fire;
                glowColour = c;
            }
            // Back from the object's frame in metres to the world: the object's matrix without its scale.
            if (_ObjectSpace > 0.5) pn = normalize(mul((float3x3)unity_ObjectToWorld, pn / scale));
            worldN = pn;
#endif

            // The grade: less colour, darker.
            float luma2 = dot(albedo, float3(0.299, 0.587, 0.114));
            albedo = lerp(luma2.xxx, albedo, _Saturation) * _Darken;

            // Grime: world noise, darker near the floor on upright faces.
            float grime = 1.0;
            if (_Noise > 0)
            {
                float big = fbm(IN.worldPos * _NoiseScale);
                float fine = noise3(IN.worldPos * _NoiseScale * 9.0);
                grime = lerp(1.0, (0.55 + 0.6 * big) * (0.85 + 0.25 * fine), _Noise);
            }
            float upright = 1.0 - abs(nW.y);
            grime *= lerp(1.0, lerp(0.55, 1.0, saturate(IN.worldPos.y / 1.4)), _Low * upright);

            // Faces turned away from the eye darker.
            float3 view = normalize(_WorldSpaceCameraPos - IN.worldPos);
            float facing = saturate(dot(view, nW));
            float edge = lerp(1.0, lerp(0.55, 1.0, facing), _Edge);

            o.Albedo = albedo * grime * edge;
            o.Normal = normalize(float3(dot(worldN, tW), dot(worldN, bW), dot(worldN, nW)));
            o.Metallic = arm.b * _Metal;
            o.Smoothness = (1.0 - max(arm.g, _Rough)) * lerp(0.6, 1.0, grime);
            o.Occlusion = lerp(1.0, arm.r, _AO);
            o.Emission = glowColour * glow;
            o.Alpha = 1;
        }
        ENDCG
    }
    FallBack "Legacy Shaders/VertexLit"
}
