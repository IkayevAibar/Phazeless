using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Feedback
{
    /// <summary>
    /// A run's card, lightning (PerkCueKind.Lightning): a bolt seen for a moment, a thin bright
    /// column from above down onto the one struck, in three crooked pieces, and a strong cold light
    /// that flickers and goes out. Only to be seen: no collider, nothing else touches it. No shader
    /// of its own: the project's runtime material, lit from inside (emission).
    /// </summary>
    public sealed class LightningBolt : MonoBehaviour
    {
        public static readonly Color Colour = new Color(0.65f, 0.85f, 1f);
        /// <summary>Seconds it is seen; metres it falls from; the light's strength and reach.</summary>
        public const float Seconds = 0.28f, Height = 7f, Intensity = 9f, Range = 10f;

        Light _light;
        Material _material;
        float _age;

        public static int Alive { get; private set; }
        /// <summary>Bolts shown so far (tests).</summary>
        public static int Shown { get; private set; }

        public static LightningBolt Show(Transform parent, Vector3 at)
        {
            var go = new GameObject("Lightning Bolt");
            if (parent != null) go.transform.SetParent(parent, false);
            go.transform.position = at + Vector3.up * 1.2f; // the light a little above the one struck (the pieces are placed in world space)
            var b = go.AddComponent<LightningBolt>();
            b._material = RuntimeMaterials.Create(Colour);
            b._material.EnableKeyword("_EMISSION");
            if (b._material.HasProperty("_EmissionColor")) b._material.SetColor("_EmissionColor", Colour * 6f);
            // Three pieces, each a little aside from the last: a bolt is not a ruler's line.
            var top = at + Vector3.up * Height;
            var rng = new System.Random(unchecked((int)(at.x * 1000f) ^ (int)(at.z * 7919f)));
            var a = top;
            for (int i = 1; i <= 3; i++)
            {
                var next = i == 3 ? at : Vector3.Lerp(top, at, i / 3f) + new Vector3((float)rng.NextDouble() - 0.5f, 0f, (float)rng.NextDouble() - 0.5f) * 1.2f;
                b.Piece(a, next, i == 3 ? 0.07f : 0.1f);
                a = next;
            }
            b._light = go.AddComponent<Light>();
            b._light.type = LightType.Point;
            b._light.color = Colour;
            b._light.range = Range;
            b._light.intensity = Intensity;
            b._light.shadows = LightShadows.None;
            Phazeless.Looks.DarkAtmosphere.Signal(b._light); // never dropped among the torches
            Alive++;
            Shown++;
            return b;
        }

        void Piece(Vector3 from, Vector3 to, float width)
        {
            var piece = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Object.Destroy(piece.GetComponent<Collider>());
            piece.name = "Piece";
            piece.transform.SetParent(transform, true);
            piece.transform.position = (from + to) * 0.5f;
            piece.transform.up = (to - from).normalized;
            piece.transform.localScale = new Vector3(width, (to - from).magnitude * 0.5f, width); // a cylinder is 2 high
            var r = piece.GetComponent<Renderer>();
            r.sharedMaterial = _material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        void Update()
        {
            _age += Time.unscaledDeltaTime; // a hit-stop does not hold it
            float t = Mathf.Clamp01(_age / Seconds);
            // Flickers twice, then fades.
            float flicker = t < 0.15f ? 1f : t < 0.3f ? 0.3f : t < 0.45f ? 1f : 1f - t;
            if (_light != null) _light.intensity = Intensity * flicker;
            if (_age >= Seconds) Destroy(gameObject);
        }

        void OnDestroy()
        {
            Alive--;
            if (_material != null) Destroy(_material);
        }
    }
}
