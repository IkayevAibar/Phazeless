using System.Collections.Generic;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>What the hazards of a floor share: whether this peer decides (deals damage) and the floor's clock.</summary>
    public abstract class Hazard : MonoBehaviour
    {
        public DungeonWorld World;
        public HazardLayout Layout;

        /// <summary>Damage is dealt here (offline, the host); a co-op client only shows.</summary>
        protected bool Decides => World == null || World.Simulates;
        protected double Clock => World != null && World.Clock != null ? World.Clock() : Time.timeAsDouble;

        /// <summary>A hazard's blow: whoever threw the body there is the one who struck it (a kick onto spikes is the kicker's kill), and a card may make it worse for enemies.</summary>
        protected static float Hurt(Health h, BodyPartId part, Vector3 point, float damage, bool piercing, float poise, HitSource source)
        {
            var by = Thrown.ByOf(h);
            if (by != null && by.TryGetComponent<PlayerMoves>(out var m) && m.Perks.HazardFactor > 0f && PlayerMoves.MayHurt(by, h)) damage *= m.Perks.HazardFactor;
            if (by != null && !PlayerMoves.MayHurt(by, h)) by = null; // a friend pushed there: the hazard's own blow, nobody's
            var hit = new HitInfo { Part = part, Point = point, Damage = damage, Source = source, Attacker = by != null ? by.gameObject : null };
            if (piercing) hit.Piercing = damage;
            float dealt = h.ApplyHit(hit);
            if (poise > 0f) h.TakePoise(poise);
            return dealt;
        }

        protected static Material Mat(Color c) => RuntimeMaterials.Create(c);

        protected static GameObject Cube(Transform parent, string name, Vector3 localCentre, Vector3 size, Material m)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            Object.Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localCentre;
            go.transform.localScale = size;
            go.GetComponent<Renderer>().sharedMaterial = m;
            return go;
        }

        protected static GameObject Shape(PrimitiveType type, Transform parent, string name, Vector3 localCentre, Vector3 size, Material m, bool keepCollider = false)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            if (!keepCollider) Object.Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localCentre;
            go.transform.localScale = size;
            go.GetComponent<Renderer>().sharedMaterial = m;
            return go;
        }

        protected static BoxCollider Trigger(GameObject go, Vector3 centre, Vector3 size)
        {
            var box = go.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.center = centre;
            box.size = size;
            return box;
        }

        /// <summary>Hazards made in this process (for tests and the log).</summary>
        public static int Hits { get; protected set; }

        /// <summary>Build the hazards of a floor under <paramref name="root"/>; braziers go among the loose bodies (after the crates, the same order on every peer).</summary>
        public static void BuildAll(DungeonWorld world, List<HazardLayout> hazards)
        {
            var parent = new GameObject("Hazards").transform;
            parent.SetParent(world.transform, false);
            foreach (var h in hazards)
            {
                var c = h.Center;
                var go = new GameObject(h.Kind + " " + h.Room);
                go.transform.SetParent(h.Kind == HazardKind.Brazier ? world.transform : parent, false);
                go.transform.position = new Vector3(c.x, 0f, c.y);
                Hazard made;
                switch (h.Kind)
                {
                    case HazardKind.SpikeBed: made = go.AddComponent<SpikeBed>(); break;
                    case HazardKind.FloorSpikes: made = go.AddComponent<FloorSpikes>(); break;
                    default: made = go.AddComponent<Brazier>(); break;
                }
                made.World = world;
                made.Layout = h;
                made.Build();
                world.Hazards.Add(made);
                if (made is Brazier b) world.Crates.Add(b.Body);
            }
        }

        protected abstract void Build();

        // What a trigger finds is done after the physics step, not within its callback (as the sword's blows).
        protected readonly List<System.Action> Later = new List<System.Action>();

        void FixedUpdate()
        {
            if (Later.Count == 0) return;
            var now = Later.ToArray();
            Later.Clear();
            foreach (var a in now) a();
        }
    }

    /// <summary>A low bed of spikes: a body that lands on it fast (thrown, kicked, falling) is hurt a lot; walking on it, a little every moment.</summary>
    public sealed class SpikeBed : Hazard
    {
        public static readonly Color BaseColor = new Color(0.45f, 0.09f, 0.08f), SpikeColor = new Color(0.86f, 0.84f, 0.78f);
        readonly Dictionary<Health, float> _next = new Dictionary<Health, float>();
        public int Blows { get; private set; }

        protected override void Build()
        {
            var a = Layout.Area;
            if (Phazeless.Looks.Look.KayKitOn)
            {
                // The pack's spiked tile (4 m square, spikes 2 m high), pressed down to the bed's size.
                var look = new GameObject("Bed Look");
                look.transform.SetParent(transform, false);
                look.transform.localScale = new Vector3(a.Width / 4f, 0.36f / 2.1f, a.Depth / 4f);
                Phazeless.Looks.KayKit.Spawn(Phazeless.Looks.KayKit.Dungeon, "floor_tile_big_spikes",
                    Phazeless.Looks.KayKit.Material(Phazeless.Looks.KayKit.Dungeon, Phazeless.Looks.KayKit.DungeonTexture), look.transform);
                Cube(transform, "Bed", new Vector3(0f, 0.01f, 0f), new Vector3(a.Width, 0.02f, a.Depth), Mat(BaseColor));
                Trigger(gameObject, new Vector3(0f, 0.3f, 0f), new Vector3(a.Width, 0.6f, a.Depth));
                return;
            }
            Cube(transform, "Bed", new Vector3(0f, 0.04f, 0f), new Vector3(a.Width, 0.08f, a.Depth), Mat(BaseColor));
            var spike = Mat(SpikeColor);
            int nx = Mathf.Max(2, Mathf.RoundToInt(a.Width / 0.22f)), nz = Mathf.Max(2, Mathf.RoundToInt(a.Depth / 0.22f));
            for (int i = 0; i < nx; i++)
                for (int j = 0; j < nz; j++)
                {
                    var p = new Vector3((i + 0.5f) / nx * a.Width - a.Width * 0.5f, 0.2f, (j + 0.5f) / nz * a.Depth - a.Depth * 0.5f);
                    var s = Cube(transform, "Spike", p, new Vector3(0.05f, 0.26f, 0.05f), spike);
                    s.transform.localRotation = Quaternion.Euler(0f, 45f, 0f);
                }
            Trigger(gameObject, new Vector3(0f, 0.3f, 0f), new Vector3(a.Width, 0.6f, a.Depth));
        }

        void OnTriggerStay(Collider c)
        {
            if (!Decides || !Health.TryFind(c, out var h, out var part) || h.IsDead || h.IsReplica) return;
            float now = Time.time;
            if (_next.TryGetValue(h, out var t) && now < t) return;
            float speed = Mathf.Max(part.Body.linearVelocity.magnitude, h.Ragdoll.Pelvis.linearVelocity.magnitude);
            bool fast = speed >= HazardDefaults.BedFastSpeed && (Thrown.ByOf(h) != null || h.Ragdoll.IsLimp || h.Ragdoll.Pelvis.linearVelocity.y < -1.5f);
            float damage = fast ? Mathf.Min(HazardDefaults.BedMaxDamage, HazardDefaults.BedFastDamage + HazardDefaults.BedDamagePerSpeed * (speed - HazardDefaults.BedFastSpeed)) : HazardDefaults.BedSlowDamage;
            var point = c.ClosestPoint(transform.position + Vector3.up * 0.2f);
            _next[h] = now + (fast ? 1f : HazardDefaults.BedTick);
            Later.Add(() =>
            {
                if (h == null || h.IsDead) return;
                var by = Thrown.ByOf(h);
                // On the body, whatever bone touched first (a foot would take half: Health's part factors).
                float dealt = Hurt(h, BodyPartId.Pelvis, point, damage, piercing: true, poise: fast ? HazardDefaults.BedPoise : 0f, source: HitSource.Spikes);
                Blows++;
                Hits++;
                MoveCues.Tell(new MoveCue { Kind = MoveCueKind.Spikes, Point = point, Strength = fast ? 1f : 0.4f, On = h, By = by });
                DungeonRun.Log(FormattableInvariant($"spikes on={h.name.Replace(' ', '_')} fast={(fast ? 1 : 0)} speed={speed:F1} damage={dealt:F1} hp={h.Current:F1}"));
            });
        }

        static string FormattableInvariant(System.FormattableString s) => System.FormattableString.Invariant(s);
    }

    /// <summary>A plate whose spikes come up in a cycle everyone can see: grey (down), orange (about to come up), red with spikes (up: hurts once).</summary>
    public sealed class FloorSpikes : Hazard
    {
        public static readonly Color DownColor = new Color(0.33f, 0.33f, 0.36f), WarnColor = new Color(0.95f, 0.55f, 0.1f), UpColor = new Color(0.75f, 0.12f, 0.1f);
        Renderer _plate;
        Transform _spikes;
        Material _down, _warn, _up;
        int _lastCycle = int.MinValue;
        readonly HashSet<Health> _struckThisCycle = new HashSet<Health>();
        public enum Phase { Down, Warning, Up }
        public Phase Now { get; private set; }
        public int Blows { get; private set; }

        protected override void Build()
        {
            var a = Layout.Area;
            _down = Mat(DownColor); _warn = Mat(WarnColor); _up = Mat(UpColor);
            _plate = Cube(transform, "Plate", new Vector3(0f, 0.02f, 0f), new Vector3(a.Width, 0.04f, a.Depth), _down).GetComponent<Renderer>();
            var frame = Mat(new Color(0.15f, 0.14f, 0.13f));
            Cube(transform, "Rim N", new Vector3(0f, 0.03f, a.Depth * 0.5f), new Vector3(a.Width + 0.1f, 0.06f, 0.05f), frame);
            Cube(transform, "Rim S", new Vector3(0f, 0.03f, -a.Depth * 0.5f), new Vector3(a.Width + 0.1f, 0.06f, 0.05f), frame);
            // (A little higher than the other two: two tops in one plane where they cross would flicker.)
            Cube(transform, "Rim E", new Vector3(a.Width * 0.5f, 0.035f, 0f), new Vector3(0.05f, 0.07f, a.Depth + 0.1f), frame);
            Cube(transform, "Rim W", new Vector3(-a.Width * 0.5f, 0.035f, 0f), new Vector3(0.05f, 0.07f, a.Depth + 0.1f), frame);
            _spikes = new GameObject("Spikes").transform;
            _spikes.SetParent(transform, false);
            var steel = Mat(new Color(0.85f, 0.85f, 0.88f));
            const int n = 6;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    var s = Cube(_spikes, "Spike", new Vector3((i + 0.5f) / n * a.Width - a.Width * 0.5f, 0.2f, (j + 0.5f) / n * a.Depth - a.Depth * 0.5f), new Vector3(0.05f, 0.4f, 0.05f), steel);
                    s.transform.localRotation = Quaternion.Euler(0f, 45f, 0f);
                }
            Trigger(gameObject, new Vector3(0f, 0.4f, 0f), new Vector3(a.Width - 0.1f, 0.8f, a.Depth - 0.1f));
            Show(0f);
        }

        float CycleTime(out int cycle)
        {
            double t = Clock + Layout.Phase;
            cycle = (int)System.Math.Floor(t / HazardDefaults.PlateCycle);
            return (float)(t - cycle * (double)HazardDefaults.PlateCycle);
        }

        void Update() => Show(CycleTime(out _));

        void Show(float t)
        {
            Now = t < HazardDefaults.PlateDown ? Phase.Down : t < HazardDefaults.PlateDown + HazardDefaults.PlateWarning ? Phase.Warning : Phase.Up;
            if (_plate != null) _plate.sharedMaterial = Now == Phase.Down ? _down : Now == Phase.Warning ? _warn : _up;
            if (_spikes == null) return;
            float y;
            if (Now == Phase.Down) y = -0.42f;
            else if (Now == Phase.Warning) y = -0.42f + 0.1f * Mathf.PingPong((t - HazardDefaults.PlateDown) * 8f, 1f); // rattling
            else
            {
                float u = t - HazardDefaults.PlateDown - HazardDefaults.PlateWarning;
                y = Mathf.Lerp(-0.42f, 0f, Mathf.Clamp01(u / 0.06f)) - (u > HazardDefaults.PlateUp - 0.15f ? 0.42f * (u - (HazardDefaults.PlateUp - 0.15f)) / 0.15f : 0f);
            }
            _spikes.localPosition = new Vector3(0f, y, 0f);
        }

        void OnTriggerStay(Collider c)
        {
            if (!Decides) return;
            float t = CycleTime(out int cycle);
            if (cycle != _lastCycle) { _lastCycle = cycle; _struckThisCycle.Clear(); }
            if (t < HazardDefaults.PlateDown + HazardDefaults.PlateWarning) return;
            if (!Health.TryFind(c, out var h, out var part) || h.IsDead || h.IsReplica || !_struckThisCycle.Add(h)) return;
            var point = c.ClosestPoint(transform.position);
            Later.Add(() =>
            {
                if (h == null || h.IsDead) return;
                var by = Thrown.ByOf(h);
                float dealt = Hurt(h, BodyPartId.Pelvis, point, HazardDefaults.PlateDamage, piercing: true, poise: HazardDefaults.PlatePoise, source: HitSource.FloorSpikes);
                Blows++;
                Hits++;
                MoveCues.Tell(new MoveCue { Kind = MoveCueKind.Spikes, Point = point, Strength = 0.8f, On = h, By = by });
                DungeonRun.Log(System.FormattableString.Invariant($"floor spikes on={h.name.Replace(' ', '_')} damage={dealt:F1} hp={h.Current:F1}"));
            });
        }
    }

    /// <summary>A fire bowl on a stand: a loose body (it goes over the wire as a crate does). Knocked past <see cref="HazardDefaults.SpillTilt"/> it spills burning coals.</summary>
    public sealed class Brazier : Hazard
    {
        public static readonly Color IronColor = new Color(0.18f, 0.17f, 0.17f), CoalColor = new Color(1f, 0.55f, 0.12f), AshColor = new Color(0.25f, 0.2f, 0.18f);
        public Rigidbody Body { get; private set; }
        public bool Spilled { get; private set; }
        public FirePatch Fire { get; private set; }
        Renderer _coals;
        Light _light;

        protected override void Build()
        {
            Body = gameObject.AddComponent<Rigidbody>();
            Body.mass = 10f;
            Body.centerOfMass = new Vector3(0f, 0.75f, 0f);
            var stand = gameObject.AddComponent<CapsuleCollider>();
            stand.center = new Vector3(0f, 0.45f, 0f);
            stand.radius = 0.12f;
            stand.height = 0.9f;
            var foot = gameObject.AddComponent<BoxCollider>();
            foot.center = new Vector3(0f, 0.04f, 0f);
            foot.size = new Vector3(0.45f, 0.08f, 0.45f);
            var bowl = gameObject.AddComponent<BoxCollider>();
            bowl.center = new Vector3(0f, 0.98f, 0f);
            bowl.size = new Vector3(0.6f, 0.18f, 0.6f);
            // The dark look: rusty iron (Poly Haven, projected from the brazier so it stays on it when it tips). Looks only.
            var iron = (Phazeless.Looks.Look.DarkOn ? Phazeless.Looks.PolyHaven.For(Phazeless.Looks.PolyHaven.Use.Iron) : null) ?? Mat(IronColor);
            Shape(PrimitiveType.Cylinder, transform, "Stand", new Vector3(0f, 0.45f, 0f), new Vector3(0.12f, 0.45f, 0.12f), iron);
            Shape(PrimitiveType.Cylinder, transform, "Foot", new Vector3(0f, 0.04f, 0f), new Vector3(0.45f, 0.04f, 0.45f), iron);
            Shape(PrimitiveType.Cylinder, transform, "Bowl", new Vector3(0f, 0.98f, 0f), new Vector3(0.62f, 0.09f, 0.62f), iron);
            _coals = Shape(PrimitiveType.Sphere, transform, "Coals", new Vector3(0f, 1.07f, 0f), new Vector3(0.5f, 0.14f, 0.5f), Mat(CoalColor)).GetComponent<Renderer>();
            var lightGo = new GameObject("Glow");
            lightGo.transform.SetParent(transform, false);
            lightGo.transform.localPosition = new Vector3(0f, 1.3f, 0f);
            _light = lightGo.AddComponent<Light>();
            _light.type = LightType.Point;
            _light.color = new Color(1f, 0.55f, 0.2f);
            _light.range = 4f;
            _light.intensity = 1.6f;
            _light.shadows = LightShadows.None;
            Phazeless.Looks.DarkAtmosphere.Signal(_light);
        }

        void Update()
        {
            if (Spilled || Body == null) return;
            if (Vector3.Angle(transform.up, Vector3.up) > HazardDefaults.SpillTilt) Spill();
            else if (_light != null) _light.intensity = 1.6f + 0.25f * Mathf.Sin(Time.time * 11f) * Mathf.Sin(Time.time * 3.7f);
        }

        /// <summary>The coals out on the floor (both peers see it; the one that decides deals the fire's damage).</summary>
        public void Spill()
        {
            if (Spilled) return;
            Spilled = true;
            if (_coals != null) _coals.sharedMaterial = Mat(AshColor);
            if (_light != null) _light.enabled = false;
            var at = transform.position + transform.up * 0.95f;
            at.y = 0f;
            var go = new GameObject("Burning floor");
            go.transform.SetParent(World != null ? World.transform : transform.parent, false);
            go.transform.position = at;
            Fire = go.AddComponent<FirePatch>();
            Fire.Begin(World, Thrown.ByOf(this));
            MoveCues.Tell(new MoveCue { Kind = MoveCueKind.Fire, Point = at + Vector3.up * 0.2f, Strength = 0.9f, By = Thrown.ByOf(this) });
            DungeonRun.Log(System.FormattableString.Invariant($"brazier spilled room={Layout.Room} at={at.x:F1},{at.z:F1} by={(Thrown.ByOf(this) != null ? Thrown.ByOf(this).name.Replace(' ', '_') : "nobody")}"));
        }
    }

    /// <summary>Burning coals on the floor: whoever stands in them burns, a blow every tick, for some seconds.</summary>
    public sealed class FirePatch : MonoBehaviour
    {
        DungeonWorld _world;
        Health _by;
        float _until;
        readonly Dictionary<Health, float> _next = new Dictionary<Health, float>();
        Transform[] _flames;
        Light _light;
        public int Blows { get; private set; }
        public bool Burning => Time.time < _until;

        public void Begin(DungeonWorld world, Health by)
        {
            _world = world;
            _by = by;
            _until = Time.time + HazardDefaults.FireSeconds;
            var embers = RuntimeMaterials.Create(new Color(0.9f, 0.25f, 0.05f));
            var flame = RuntimeMaterials.Create(new Color(1f, 0.8f, 0.2f));
            float r = HazardDefaults.FireRadius;
            var disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Object.Destroy(disc.GetComponent<Collider>());
            disc.transform.SetParent(transform, false);
            disc.transform.localPosition = new Vector3(0f, 0.015f, 0f);
            disc.transform.localScale = new Vector3(r * 2f, 0.01f, r * 2f);
            disc.GetComponent<Renderer>().sharedMaterial = embers;
            _flames = new Transform[7];
            for (int i = 0; i < _flames.Length; i++)
            {
                var f = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Object.Destroy(f.GetComponent<Collider>());
                f.transform.SetParent(transform, false);
                float ang = i * 2.4f, d = i == 0 ? 0f : r * (0.35f + 0.08f * i);
                f.transform.localPosition = new Vector3(Mathf.Cos(ang) * d, 0.2f, Mathf.Sin(ang) * d);
                f.GetComponent<Renderer>().sharedMaterial = flame;
                _flames[i] = f.transform;
            }
            var lg = new GameObject("Firelight");
            lg.transform.SetParent(transform, false);
            lg.transform.localPosition = Vector3.up * 0.8f;
            _light = lg.AddComponent<Light>();
            _light.type = LightType.Point;
            _light.color = new Color(1f, 0.5f, 0.15f);
            _light.range = 5f;
            _light.intensity = 2f;
            _light.shadows = LightShadows.None;
            Phazeless.Looks.DarkAtmosphere.Signal(_light);
        }

        void Update()
        {
            float left = _until - Time.time;
            if (left <= 0f) { Destroy(gameObject); return; }
            float fade = Mathf.Clamp01(left / 1.5f);
            for (int i = 0; i < _flames.Length; i++)
            {
                float s = (0.25f + 0.15f * Mathf.PerlinNoise(Time.time * 4f, i * 1.7f)) * fade;
                _flames[i].localScale = new Vector3(s, s * 1.8f, s);
            }
            if (_light != null) _light.intensity = 2f * fade * (0.8f + 0.2f * Mathf.PerlinNoise(Time.time * 6f, 0.3f));
        }

        void FixedUpdate()
        {
            if (!Burning || (_world != null && !_world.Simulates)) return;
            var all = CharacterRegistry.All;
            var at = transform.position;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (h == null || h.IsDead || h.IsReplica || h.Ragdoll == null || h.Ragdoll.Parts == null || h.gameObject.scene != gameObject.scene) continue;
                var p = h.Ragdoll.Pelvis.position;
                if (p.y - at.y > 1.4f) continue;
                p.y = at.y;
                if (Vector3.Distance(p, at) > HazardDefaults.FireRadius) continue;
                if (_next.TryGetValue(h, out var t) && Time.time < t) continue;
                _next[h] = Time.time + HazardDefaults.FireTick;
                var by = _by != null && PlayerMoves.MayHurt(_by, h) ? _by : null;
                float damage = HazardDefaults.FireDamage;
                if (by != null && by.TryGetComponent<PlayerMoves>(out var m) && m.Perks.HazardFactor > 0f) damage *= m.Perks.HazardFactor;
                h.ApplyHit(new HitInfo { Part = BodyPartId.Pelvis, Point = h.Ragdoll.Pelvis.position, Damage = damage, Source = HitSource.Fire, Attacker = by != null ? by.gameObject : null });
                Blows++;
            }
        }
    }
}
