using System.Collections.Generic;
using Phazeless.CameraRig;
using UnityEngine;

namespace Phazeless.Looks
{
    /// <summary>
    /// The dark look's light and air (<see cref="Look.DarkOn"/>): next to no ambient light and no
    /// sun, torches and braziers that flicker and throw shadows (the nearest few: see
    /// <see cref="TorchLight"/>), a dim lantern over the player so a fight stays readable, black
    /// beyond, and the camera's grade (<see cref="GrimGrade"/>). Only looks: nothing here has a
    /// collider or changes what anything does. Nothing of it goes over the wire.
    /// </summary>
    public static class DarkAtmosphere
    {
        public static readonly Color Ambient = new Color(0.12f, 0.115f, 0.13f);
        public static readonly Color Background = new Color(0.006f, 0.006f, 0.008f);
        public static readonly Color FireColor = new Color(1f, 0.56f, 0.26f);

        /// <summary>The scene's light: call where the bright look would make its sun (and make none).</summary>
        public static void Scene()
        {
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = Ambient;
            RenderSettings.skybox = null;
            // Steel reflects next to nothing but the torches: no sky down here.
            RenderSettings.defaultReflectionMode = UnityEngine.Rendering.DefaultReflectionMode.Custom;
            RenderSettings.customReflectionTexture = Reflection();
            RenderSettings.reflectionIntensity = 1f;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = Background;
            RenderSettings.fogStartDistance = 16f;
            RenderSettings.fogEndDistance = 34f;
            // Torches, the lantern, braziers and the warning glints are all point lights.
            QualitySettings.pixelLightCount = Mathf.Max(QualitySettings.pixelLightCount, 8);
            QualitySettings.shadowDistance = Mathf.Min(QualitySettings.shadowDistance, 30f);
            foreach (var l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (l.type == LightType.Directional) l.enabled = false;
        }

        static Cubemap _reflection;

        /// <summary>What steel reflects: a dim, greyish glow around and above it, black below (made once, 16 px a face).</summary>
        static Cubemap Reflection()
        {
            if (_reflection != null) return _reflection;
            const int n = 16;
            _reflection = new Cubemap(n, TextureFormat.RGBA32, false) { name = "Dark reflection", hideFlags = HideFlags.DontSave };
            var px = new Color[n * n];
            foreach (CubemapFace face in System.Enum.GetValues(typeof(CubemapFace)))
            {
                if (face == CubemapFace.Unknown) continue;
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float u = (x + 0.5f) / n * 2f - 1f, v = (y + 0.5f) / n * 2f - 1f;
                        // Direction's height: up faces are +Y, down -Y; the sides go from -1 (bottom row) to 1.
                        float h = face == CubemapFace.PositiveY ? 1f : face == CubemapFace.NegativeY ? -1f : -v;
                        float glow = Mathf.Clamp01(1f - Mathf.Abs(h - 0.25f) * 1.4f) * (0.8f + 0.2f * (1f - Mathf.Abs(u)));
                        px[y * n + x] = new Color(0.2f, 0.18f, 0.16f) * glow + new Color(0.015f, 0.016f, 0.02f);
                    }
                _reflection.SetPixels(px, face);
            }
            _reflection.Apply(false, false);
            return _reflection;
        }

        /// <summary>The camera's part: black beyond, the grade, and the lantern over what it follows.</summary>
        public static void Camera(Camera cam)
        {
            if (cam == null) return;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Background;
            cam.allowHDR = true;
            if (cam.GetComponent<GrimGrade>() == null) cam.gameObject.AddComponent<GrimGrade>();
            if (cam.GetComponent<Lantern>() == null) cam.gameObject.AddComponent<Lantern>();
        }

        /// <summary>A torch's flame light at <paramref name="local"/> under <paramref name="parent"/>: warm, flickering, shadows when near the camera.</summary>
        public static Light Torch(Transform parent, Vector3 local, float intensity = 2.1f, float range = 7.5f)
        {
            var go = new GameObject("Torch Light");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = local;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = FireColor;
            l.range = range;
            l.intensity = intensity;
            l.shadows = LightShadows.None;
            l.shadowStrength = 0.92f;
            l.shadowBias = 0.03f;
            l.shadowNormalBias = 0.3f;
            go.AddComponent<TorchLight>().Base = intensity;
            return l;
        }

        /// <summary>A light that must never be dropped to a vertex light when many shine at once (signals: a warning glint, fire on a hazard).</summary>
        public static void Signal(Light l)
        {
            if (l != null && Look.DarkOn) l.renderMode = LightRenderMode.ForcePixel;
        }

        /// <summary>Its renderers cast no shadow (a torch's own bracket would shadow its flame).</summary>
        public static void NoShadows(GameObject go)
        {
            if (go == null) return;
            foreach (var r in go.GetComponentsInChildren<Renderer>(true)) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
    }

    /// <summary>
    /// A torch's flame: its light flickers (noise seeded by where it is, never the game's random
    /// numbers), and casts shadows only while it is one of the <see cref="ShadowCasters"/> nearest
    /// to the camera's focus: point-light shadows are six renders each.
    /// </summary>
    public sealed class TorchLight : MonoBehaviour
    {
        public const int ShadowCasters = 3;
        public float Base = 2f;
        static readonly List<TorchLight> All = new List<TorchLight>();
        Light _light;
        float _seed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => All.Clear();

        void OnEnable()
        {
            _light = GetComponent<Light>();
            var p = transform.position;
            _seed = Mathf.Repeat(p.x * 7.13f + p.z * 3.71f, 100f);
            All.Add(this);
            if (_light != null && LookProbe.Off("torches")) _light.enabled = false;
        }

        void OnDisable() => All.Remove(this);

        void Update()
        {
            if (_light == null) return;
            float t = Time.time;
            float n = Mathf.PerlinNoise(_seed, t * 3.1f) * 0.6f + Mathf.PerlinNoise(_seed + 17f, t * 9.7f) * 0.4f;
            _light.intensity = Base * (0.78f + 0.4f * n);
        }

        /// <summary>Lets the nearest few to <paramref name="focus"/> cast shadows.</summary>
        public static void BudgetShadows(Vector3 focus)
        {
            var near = new List<(float, TorchLight)>(All.Count);
            foreach (var t in All)
                if (t != null && t._light != null) near.Add(((t.transform.position - focus).sqrMagnitude, t));
            near.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            for (int i = 0; i < near.Count; i++)
                near[i].Item2._light.shadows = i < ShadowCasters && near[i].Item1 < 15f * 15f && !LookProbe.Off("shadows") ? LightShadows.Soft : LightShadows.None;
        }
    }

    /// <summary>
    /// A dim light carried over what the camera follows (the camera's own player: on a co-op
    /// client its own), so the fight is readable in a dark room. No shadows. Also hands out the
    /// torches' shadows (<see cref="TorchLight.BudgetShadows"/>).
    /// </summary>
    [DefaultExecutionOrder(10001)]
    public sealed class Lantern : MonoBehaviour
    {
        public float Height = 2.6f, Intensity = 2f, Range = 10f;
        /// <summary>What it hangs over when the camera follows nothing (the duel's middle).</summary>
        public Transform Over;
        Light _light;
        FollowCamera _follow;
        float _nextBudget;

        void Start()
        {
            _follow = GetComponent<FollowCamera>();
            var go = new GameObject("Lantern");
            _light = go.AddComponent<Light>();
            _light.type = LightType.Point;
            _light.color = new Color(1f, 0.8f, 0.6f);
            _light.intensity = Intensity;
            _light.range = Range;
            _light.shadows = LightShadows.None;
            _light.renderMode = LightRenderMode.ForcePixel;
        }

        void OnDestroy()
        {
            if (_light != null) Destroy(_light.gameObject);
        }

        void LateUpdate()
        {
            var target = Over != null ? Over : _follow != null ? _follow.Target : null;
            if (_light == null) return;
            _light.enabled = target != null;
            if (target == null) return;
            var p = target.position;
            _light.transform.position = new Vector3(p.x, p.y + Height, p.z);
            if (Time.unscaledTime >= _nextBudget)
            {
                _nextBudget = Time.unscaledTime + 0.25f;
                TorchLight.BudgetShadows(p);
            }
        }
    }

    /// <summary>
    /// The camera's grade in the dark look (shader Hidden/Phazeless/GrimGrade, in Resources so the
    /// build has it). Does nothing where it cannot draw (no graphics device, no shader support).
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public sealed class GrimGrade : MonoBehaviour
    {
        public const string ShaderPath = "Shaders/PhazelessGrimGrade";
        public float Threshold = 1.05f, Bloom = 0.8f, Exposure = 1.25f, Saturation = 0.66f, Contrast = 1.12f, Vignette = 0.55f, Grain = 0.035f;
        public Color Shadows = new Color(0.8f, 0.9f, 1.12f), Highlights = new Color(1.08f, 1f, 0.88f);
        Material _mat;
        const int Levels = 5;
        readonly RenderTexture[] _chain = new RenderTexture[Levels]; // (kept: no new array every frame)

        void OnEnable()
        {
            var s = Resources.Load<Shader>(ShaderPath);
            if (LookProbe.Off("grade") || s == null || !s.isSupported || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) { enabled = false; return; }
            _mat = new Material(s) { hideFlags = HideFlags.HideAndDontSave };
            GetComponent<Camera>().allowHDR = true;
        }

        void OnDisable()
        {
            if (_mat != null) Destroy(_mat);
            _mat = null;
        }

        void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            if (_mat == null) { Graphics.Blit(src, dst); return; }
            _mat.SetFloat("_Threshold", Threshold);
            _mat.SetFloat("_BloomAmount", Bloom);
            _mat.SetFloat("_Exposure", Exposure);
            _mat.SetFloat("_Saturation", Saturation);
            _mat.SetFloat("_Contrast", Contrast);
            _mat.SetFloat("_Vignette", Vignette);
            _mat.SetFloat("_Grain", Grain);
            _mat.SetFloat("_Seed", Mathf.Repeat(Time.unscaledTime * 37.1f, 1000f));
            _mat.SetVector("_Shadows", Shadows);
            _mat.SetVector("_Highlights", Highlights);

            var fmt = src.format;
            int w = src.width / 2, h = src.height / 2;
            const int levels = Levels;
            var chain = _chain;
            chain[0] = RenderTexture.GetTemporary(w, h, 0, fmt);
            Graphics.Blit(src, chain[0], _mat, 0);
            int n = 1;
            for (; n < levels; n++)
            {
                w /= 2; h /= 2;
                if (w < 4 || h < 4) break;
                chain[n] = RenderTexture.GetTemporary(w, h, 0, fmt);
                Graphics.Blit(chain[n - 1], chain[n], _mat, 1);
            }
            for (int i = n - 1; i > 0; i--) Graphics.Blit(chain[i], chain[i - 1], _mat, 2);
            _mat.SetTexture("_Bloom", chain[0]);
            Graphics.Blit(src, dst, _mat, 3);
            for (int i = 0; i < n; i++) { RenderTexture.ReleaseTemporary(chain[i]); chain[i] = null; }
        }
    }
}
