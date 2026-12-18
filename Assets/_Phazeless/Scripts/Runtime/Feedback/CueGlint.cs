using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Feedback
{
    /// <summary>
    /// The glint of a blow that is coming (AI.EnemyCues): a bright spot with a light, on the weapon's
    /// head or on a body, that swells until the blow can hurt and then goes out. Only to be seen:
    /// no collider, nothing else touches it.
    /// </summary>
    public sealed class CueGlint : MonoBehaviour
    {
        Light _light;
        Transform _spot;
        float _age, _seconds, _size, _intensity;
        bool _ring;

        public static int Alive { get; private set; }

        /// <param name="on">What it sits on (and goes with).</param>
        /// <param name="local">Where on it.</param>
        /// <param name="seconds">How long until it is over (the blow can hurt then).</param>
        /// <param name="ring">A ring on the floor that widens (the shock of a slam) instead of a spot.</param>
        public static CueGlint Show(Transform on, Vector3 local, Color color, float seconds, float size, bool ring = false)
        {
            var go = new GameObject(ring ? "Cue Ring" : "Cue Glint");
            go.transform.SetParent(on, false);
            go.transform.localPosition = local;
            var g = go.AddComponent<CueGlint>();
            g._seconds = Mathf.Max(0.15f, seconds);
            g._size = size;
            g._ring = ring;
            var spot = GameObject.CreatePrimitive(ring ? PrimitiveType.Cylinder : PrimitiveType.Sphere);
            Object.Destroy(spot.GetComponent<Collider>());
            spot.name = "Spot";
            spot.layer = on.gameObject.layer;
            spot.transform.SetParent(go.transform, false);
            spot.transform.localScale = Vector3.zero;
            var material = RuntimeMaterials.Create(color);
            material.EnableKeyword("_EMISSION");
            if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", color * 3f);
            var r = spot.GetComponent<Renderer>();
            r.sharedMaterial = material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            g._spot = spot.transform;
            g._light = go.AddComponent<Light>();
            g._light.type = LightType.Point;
            g._light.color = color;
            g._light.range = ring ? 4f : 2.2f;
            g._intensity = ring ? 3f : 2.5f;
            g._light.intensity = 0f;
            g._light.shadows = LightShadows.None;
            Phazeless.Looks.DarkAtmosphere.Signal(g._light); // a warning: never dropped among the torches
            Alive++;
            return g;
        }

        void Update()
        {
            _age += Time.deltaTime;
            float t = Mathf.Clamp01(_age / _seconds);
            if (_ring)
            {
                // Out from the middle, fading.
                float w = Mathf.Lerp(0.3f, _size, Mathf.Sqrt(t));
                _spot.localScale = new Vector3(w, 0.01f, w);
                _light.intensity = _intensity * (1f - t);
            }
            else
            {
                // Swells, and beats faster as the blow comes.
                float beat = 0.75f + 0.25f * Mathf.Sin(_age * Mathf.Lerp(12f, 30f, t));
                _spot.localScale = Vector3.one * (_size * Mathf.Lerp(0.4f, 1f, t) * beat);
                _light.intensity = _intensity * Mathf.Lerp(0.4f, 1f, t) * beat;
            }
            if (_age >= _seconds) Destroy(gameObject);
        }

        void OnDestroy()
        {
            Alive--;
            if (_spot != null)
            {
                var r = _spot.GetComponent<Renderer>();
                if (r != null && r.sharedMaterial != null) Destroy(r.sharedMaterial);
            }
        }
    }
}
