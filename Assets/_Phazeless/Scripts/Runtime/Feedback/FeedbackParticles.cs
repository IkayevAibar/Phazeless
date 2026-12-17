using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Feedback
{
    public enum ParticleKind { None, Sparks, Chips, Drops, Dust }

    /// <summary>
    /// Sparks, bone chips, drops, dust: one particle system each, built here, which keeps its
    /// particles for reuse and never has more than its cap. They collide with nothing, and every
    /// number they need comes from the effects' own dice.
    /// </summary>
    public sealed class FeedbackParticles
    {
        readonly ParticleSystem[] _systems = new ParticleSystem[5];
        readonly Material[] _materials = new Material[5];
        readonly Texture2D _soft;

        public static int CapOf(ParticleKind kind) =>
            kind == ParticleKind.Sparks ? 160 : kind == ParticleKind.Chips ? 120 : kind == ParticleKind.Drops ? 120 : kind == ParticleKind.Dust ? 80 : 0;

        public int Alive(ParticleKind kind) => _systems[(int)kind] != null ? _systems[(int)kind].particleCount : 0;

        public FeedbackParticles(Transform parent)
        {
            _soft = SoftDot();
            Make(parent, ParticleKind.Sparks, 0.9f, Flat(null));
            Make(parent, ParticleKind.Chips, 1.4f, RuntimeMaterials.Create(new Color(0.85f, 0.80f, 0.66f)));
            Make(parent, ParticleKind.Drops, 1.3f, Flat(_soft));
            Make(parent, ParticleKind.Dust, -0.02f, Flat(_soft));
        }

        /// <summary>In every build: Sprites/Default is among the shaders the project always includes.</summary>
        static Material Flat(Texture2D texture)
        {
            var m = new Material(Shader.Find("Sprites/Default")) { name = "Feedback" };
            if (texture != null) m.mainTexture = texture;
            return m;
        }

        static Texture2D SoftDot()
        {
            const int n = 32;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "Feedback dot", wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float r = new Vector2((x + 0.5f) / n * 2f - 1f, (y + 0.5f) / n * 2f - 1f).magnitude;
                    pixels[y * n + x] = new Color32(255, 255, 255, (byte)(255f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((1f - r) * 1.6f))));
                }
            t.SetPixels32(pixels);
            t.Apply(false, true);
            return t;
        }

        void Make(Transform parent, ParticleKind kind, float gravity, Material material)
        {
            var go = new GameObject(kind.ToString());
            go.SetActive(false); // not playing while it is set up
            go.transform.SetParent(parent, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.useAutoRandomSeed = false;
            ps.randomSeed = 1u + (uint)kind;
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.gravityModifier = gravity;
            main.maxParticles = CapOf(kind);
            main.startSpeed = 0f;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;
            var fade = ps.colorOverLifetime;
            var size = ps.sizeOverLifetime;
            var look = go.GetComponent<ParticleSystemRenderer>();
            look.sharedMaterial = material;
            look.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            switch (kind)
            {
                case ParticleKind.Sparks:
                    look.renderMode = ParticleSystemRenderMode.Stretch;
                    look.velocityScale = 0.035f;
                    look.lengthScale = 1f;
                    size.enabled = true;
                    size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0.2f));
                    break;
                case ParticleKind.Chips:
                    look.renderMode = ParticleSystemRenderMode.Mesh;
                    look.mesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
                    look.enableGPUInstancing = false; // the lit shader is not one for instanced particles
                    size.enabled = true;
                    size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(0.7f, 1f), new Keyframe(1f, 0f)));
                    break;
                case ParticleKind.Drops:
                    look.renderMode = ParticleSystemRenderMode.Stretch;
                    look.velocityScale = 0.015f;
                    look.lengthScale = 1f;
                    break;
                default:
                    size.enabled = true;
                    size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 0.4f, 1f, 1f));
                    fade.enabled = true;
                    var g = new Gradient();
                    g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                        new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.15f), new GradientAlphaKey(0f, 1f) });
                    fade.color = g;
                    break;
            }
            go.SetActive(true);
            _systems[(int)kind] = ps;
            _materials[(int)kind] = material;
        }

        /// <summary>How many fly, for this strength (0 .. 1).</summary>
        public static int CountFor(ParticleKind kind, float strength)
        {
            switch (kind)
            {
                case ParticleKind.Sparks: return Mathf.RoundToInt(Mathf.Lerp(8f, 26f, strength));
                case ParticleKind.Chips: return Mathf.RoundToInt(Mathf.Lerp(4f, 14f, strength));
                case ParticleKind.Drops: return Mathf.RoundToInt(Mathf.Lerp(3f, 10f, strength));
                case ParticleKind.Dust: return Mathf.RoundToInt(Mathf.Lerp(10f, 22f, strength));
                default: return 0;
            }
        }

        /// <summary>Some fly from here, mostly this way (zero: every way). Returns how many there was room for.</summary>
        /// <param name="ground">Height of the ground there: none of them is seen below it.</param>
        public int Emit(ParticleKind kind, Vector3 at, Vector3 way, float strength, ref Dice dice, float ground = float.NegativeInfinity)
        {
            var ps = _systems[(int)kind];
            if (ps == null) return 0;
            int count = Mathf.Min(CountFor(kind, strength), CapOf(kind) - ps.particleCount);
            for (int i = 0; i < count; i++)
            {
                var any = new Vector3(dice.Noise(), dice.Noise(), dice.Noise());
                var p = new ParticleSystem.EmitParams { position = at + any * 0.03f, applyShapeToPosition = false };
                switch (kind)
                {
                    case ParticleKind.Sparks:
                        p.velocity = way * 1.5f + any * Mathf.Lerp(2.5f, 5f, strength) + Vector3.up * 1.2f;
                        p.startSize = Mathf.Lerp(0.014f, 0.026f, dice.Unit());
                        p.startLifetime = Mathf.Lerp(0.15f, 0.45f, dice.Unit());
                        p.startColor = Color.Lerp(new Color(1f, 0.93f, 0.65f), new Color(1f, 0.55f, 0.15f), dice.Unit());
                        break;
                    case ParticleKind.Chips:
                        p.velocity = way * 1.5f + any * Mathf.Lerp(1.2f, 2.4f, strength) + Vector3.up * 1.5f;
                        p.startSize3D = new Vector3(Mathf.Lerp(0.035f, 0.09f, dice.Unit()), 0.02f, Mathf.Lerp(0.02f, 0.045f, dice.Unit()));
                        p.startLifetime = Mathf.Lerp(0.5f, 0.9f, dice.Unit());
                        p.rotation3D = any * 180f;
                        p.angularVelocity3D = any * 600f;
                        break;
                    case ParticleKind.Drops:
                        p.velocity = way * 1.2f + any * Mathf.Lerp(0.8f, 1.6f, strength) + Vector3.up * 0.8f;
                        p.startSize = Mathf.Lerp(0.035f, 0.075f, dice.Unit());
                        p.startLifetime = Mathf.Lerp(0.35f, 0.65f, dice.Unit());
                        p.startColor = Color.Lerp(new Color(0.23f, 0.03f, 0.03f), new Color(0.34f, 0.05f, 0.04f), dice.Unit());
                        break;
                    default:
                        var out2 = new Vector3(any.x, 0f, any.z);
                        p.position = at + out2 * 0.35f + Vector3.up * 0.08f;
                        p.velocity = out2 * Mathf.Lerp(0.5f, 1.1f, strength) + Vector3.up * 0.25f;
                        p.startSize = Mathf.Lerp(0.45f, 0.95f, dice.Unit());
                        p.startLifetime = Mathf.Lerp(0.7f, 1.3f, dice.Unit());
                        p.startColor = new Color(0.78f, 0.74f, 0.66f, Mathf.Lerp(0.3f, 0.5f, strength));
                        p.rotation = 360f * dice.Unit();
                        break;
                }
                p.startLifetime = Mathf.Min(p.startLifetime, 0.95f * SecondsToFall(p.position.y - ground - 0.02f, p.velocity.y, -Physics.gravity.y * ps.main.gravityModifierMultiplier * ps.main.gravityModifier.constant) - 0.02f);
                if (p.startLifetime > 0.01f) ps.Emit(p, 1);
            }
            return Mathf.Max(0, count);
        }

        /// <summary>Until something that high, going up that fast, is on the ground.</summary>
        static float SecondsToFall(float height, float up, float gravity)
        {
            if (float.IsInfinity(height) || gravity <= 0f) return float.PositiveInfinity;
            return height <= 0f ? 0f : (up + Mathf.Sqrt(up * up + 2f * gravity * height)) / gravity;
        }

        public void Dispose()
        {
            foreach (var m in _materials) if (m != null) Object.Destroy(m);
            Object.Destroy(_soft);
        }
    }
}
