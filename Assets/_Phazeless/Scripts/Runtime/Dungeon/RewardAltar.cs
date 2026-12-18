using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// Where a room's reward is taken: a small stone altar with a light on it, made of the simple
    /// shapes the rooms are made of. It has no collider (the rooms' path finding does not know of
    /// it, and nothing should catch on it). It shows whether this peer's player has a reward to take
    /// here: the light burns gold while it has, and is out once it was taken (or there was none for
    /// it). A child of the floor: it goes with it.
    /// </summary>
    public sealed class RewardAltar : MonoBehaviour
    {
        public int Room { get; private set; }
        /// <summary>This peer's player has a reward here, not taken yet.</summary>
        public bool Lit { get; private set; }

        Transform _gem;
        Renderer _gemRenderer;
        Light _light;
        Material _litMaterial, _outMaterial;
        float _phase;
        readonly System.Collections.Generic.List<Material> _materials = new System.Collections.Generic.List<Material>();

        static readonly Color Stone = new Color(0.42f, 0.4f, 0.38f);
        static readonly Color DarkStone = new Color(0.27f, 0.26f, 0.25f);
        static readonly Color Gold = new Color(1f, 0.78f, 0.3f);
        static readonly Color Ash = new Color(0.22f, 0.21f, 0.2f);

        public static RewardAltar Build(Transform parent, int room, Vector3 feet)
        {
            var go = new GameObject($"Reward altar {room}");
            go.transform.SetParent(parent, false);
            go.transform.position = feet;
            var altar = go.AddComponent<RewardAltar>();
            altar.Room = room;
            altar.Make();
            return altar;
        }

        void Make()
        {
            var dark = RuntimeMaterials.Create(DarkStone);
            var stone = RuntimeMaterials.Create(Stone);
            _materials.Add(dark);
            _materials.Add(stone);
            Piece(PrimitiveType.Cube, new Vector3(0f, 0.09f, 0f), new Vector3(0.95f, 0.18f, 0.95f), dark);
            Piece(PrimitiveType.Cube, new Vector3(0f, 0.55f, 0f), new Vector3(0.5f, 0.74f, 0.5f), stone);
            Piece(PrimitiveType.Cube, new Vector3(0f, 0.97f, 0f), new Vector3(0.78f, 0.1f, 0.78f), dark);
            _litMaterial = RuntimeMaterials.Create(Gold);
            if (_litMaterial.HasProperty("_EmissionColor"))
            {
                _litMaterial.EnableKeyword("_EMISSION");
                _litMaterial.SetColor("_EmissionColor", Gold * 1.6f);
            }
            _outMaterial = RuntimeMaterials.Create(Ash);
            _gem = Piece(PrimitiveType.Sphere, new Vector3(0f, 1.24f, 0f), Vector3.one * 0.3f, _litMaterial).transform;
            _gemRenderer = _gem.GetComponent<Renderer>();
            var lightGo = new GameObject("Light");
            lightGo.transform.SetParent(transform, false);
            lightGo.transform.localPosition = new Vector3(0f, 1.6f, 0f);
            _light = lightGo.AddComponent<Light>();
            _light.type = LightType.Point;
            _light.color = Gold;
            _light.range = 4.5f;
            _light.intensity = 2.2f;
            _light.shadows = LightShadows.None;
            Phazeless.Looks.DarkAtmosphere.Signal(_light);
            Show(false);
        }

        GameObject Piece(PrimitiveType shape, Vector3 at, Vector3 size, Material material)
        {
            var p = GameObject.CreatePrimitive(shape);
            // No collider: not a thing to stand on, push or be stopped by.
            var c = p.GetComponent<Collider>();
            if (c != null) DestroyImmediate(c);
            p.transform.SetParent(transform, false);
            p.transform.localPosition = at;
            p.transform.localScale = size;
            p.GetComponent<Renderer>().sharedMaterial = material;
            return p;
        }

        public void Show(bool lit)
        {
            if (lit == Lit && _light != null && _light.enabled == lit) return;
            Lit = lit;
            if (_gemRenderer != null) _gemRenderer.sharedMaterial = lit ? _litMaterial : _outMaterial;
            if (_gem != null) _gem.localScale = Vector3.one * (lit ? 0.3f : 0.2f);
            if (_light != null) _light.enabled = lit;
        }

        void Update()
        {
            if (!Lit || _gem == null) return;
            _phase += Time.deltaTime;
            _gem.localPosition = new Vector3(0f, 1.24f + 0.05f * Mathf.Sin(_phase * 2f), 0f);
        }

        void OnDestroy()
        {
            if (_litMaterial != null) Destroy(_litMaterial);
            if (_outMaterial != null) Destroy(_outMaterial);
            foreach (var m in _materials) if (m != null) Destroy(m);
        }
    }
}
