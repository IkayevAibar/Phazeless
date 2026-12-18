using System;
using System.Collections.Generic;
using Phazeless.AI;
using Phazeless.CameraRig;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Phazeless.Feedback
{
    /// <summary>Something that happened, and what was made of it here.</summary>
    public struct FeedbackEvent
    {
        public SoundKind Sound;
        public Vector3 Point;
        /// <summary>0 .. 1.</summary>
        public float Strength;
        /// <summary>It got a voice (not: muted, or no room).</summary>
        public bool Heard;
        public Force Force;
        public int Variant;
        /// <summary>The volume it was given, before the voices are turned down together (<see cref="VoicePool"/>).</summary>
        public float Loud;
        public float Pitch;
        /// <summary>A wall or a closed door is between it and the local player: quieter and duller.</summary>
        public bool Muffled;
        /// <summary>A clash that is part of one already heard (the other blade's word for it, or blades that keep grinding): no sound of its own.</summary>
        public bool Merged;
        public ParticleKind Particles;
        public int Emitted;
    }

    /// <summary>
    /// Makes what happens in one world (one scene) heard and seen. It watches and changes nothing:
    /// the game does not know that it is there. It tells what happens in the same way offline, on a
    /// co-op host and on a client, from what every peer has anyway:
    ///
    ///  - blows and deaths: <see cref="Health.Damaged"/>, <see cref="Health.Died"/>;
    ///  - weapon on weapon or shield: <see cref="Sword.Clashed"/> (a client is told by a message
    ///    of its own, it cannot see that from the poses);
    ///  - swings, steps and falls: the movement of the bodies as they are shown;
    ///  - items and doors: what the floor has of them, frame by frame.
    ///
    /// An event that comes in the middle of a physics step is only written down there; everything
    /// is made in LateUpdate. Random numbers are its own (<see cref="Dice"/>).
    /// </summary>
    [DefaultExecutionOrder(500)]
    public sealed partial class FeedbackHub : MonoBehaviour
    {
        /// <summary>
        /// A client is told of a blow before it shows it (it shows the past by so many seconds,
        /// NetProtocol.InterpolationDelay): the effects of what it is told wait for the picture.
        /// </summary>
        public const float ReplicaDelay = 0.1f;
        /// <summary>Damage of a blow that is as loud as a blow gets.</summary>
        public const float FullDamage = 35f;
        /// <summary>Damage from which a blow kicks the camera.</summary>
        public const float HardDamage = 10f;
        /// <summary>Metres from a blow or a clash within which a weapon is taken to be the one in it.</summary>
        public const float WeaponReach = 1.5f;

        /// <summary>Make sounds and particles in batch mode too, where nobody hears or sees them (tests).</summary>
        public static bool PresentInBatchMode;

        public FollowCamera Camera;
        public DungeonRun Run;
        /// <summary>Null: <see cref="FeedbackSettings.Active"/>.</summary>
        public FeedbackSettings Settings;

        public event System.Action<FeedbackEvent> Happened;
        public FeedbackVoices Voices { get; private set; }
        public FeedbackParticles Particles { get; private set; }
        public CameraKick Kick { get; private set; }

        FeedbackSettings Rules => Settings != null ? Settings : FeedbackSettings.Active;
        static bool Presenting => PresentInBatchMode || !Application.isBatchMode;

        /// <summary>One for this scene.</summary>
        public static FeedbackHub Make(Scene scene, FollowCamera camera, DungeonRun run = null)
        {
            var go = new GameObject("Feedback");
            if (scene.IsValid() && go.scene != scene) SceneManager.MoveGameObjectToScene(go, scene);
            var hub = go.AddComponent<FeedbackHub>();
            hub.Camera = camera;
            hub.Run = run;
            return hub;
        }

        // ------------------------------------------------------------------ what is watched

        sealed class Watched
        {
            public Health Health;
            public SwordArmController Arm;
            public Sword Sword;
            public Loadout Loadout;
            public Outfit? Outfit;
            public System.Action<HitInfo, float> OnDamaged;
            public System.Action OnDied;
            public System.Action<ClashInfo> OnClashed;
            public bool Seen, Placed;
            public Vector3 Pelvis, Tip;
            public readonly Vector3[] Foot = new Vector3[2];
            public readonly bool[] Stepping = new bool[2];
            public readonly float[] SinceStep = new float[2];
            public readonly SwingEar Ear = new SwingEar();
            public bool Up;
            public float DownSpeed;
        }

        sealed class Falling
        {
            public bool Landed, Seen;
            public float Fastest;
            public Vector3 At;
        }

        struct Told
        {
            public double Due;
            public SoundKind Sound;
            public Vector3 Point, Way;
            /// <summary>It sounds where this is by then (instead of at Point).</summary>
            public Transform On;
            public float Strength;
            public Force Force;
            /// <summary>Weapon met weapon: goes through <see cref="ClashChain"/>.</summary>
            public bool Clash;
            /// <summary>
            /// Decided when it is shown, from what this peer sees then (the same on host and client):
            /// a blow on <see cref="Struck"/> (on <see cref="Piece"/>, if it is armour) by the weapon
            /// nearest it; or a clash of <see cref="Owner"/>'s <see cref="Own"/> with the weapon nearest.
            /// </summary>
            public Health Struck, Owner, By;
            public ArmourSpec Piece;
            public WeaponSpec Own;
            public bool OnShield, Steel;
            public float Speed;
            public ParticleKind Particles;
            public float KickStrength;
            /// <summary>Whose ground the particles fall on.</summary>
            public ActiveRagdoll Ground;
            public Health KickIf, OrIf; // the camera is kicked if one of them is the local player
        }

        readonly List<Watched> _watched = new List<Watched>();
        readonly List<Told> _told = new List<Told>();
        readonly Dictionary<ushort, Falling> _items = new Dictionary<ushort, Falling>();
        readonly List<ushort> _goneItems = new List<ushort>();
        readonly List<bool> _doors = new List<bool>();
        ItemField _field;
        DungeonWorld _floor;
        Dice _dice = new Dice(20260101);
        readonly ClashChain _clashes = new ClashChain();
        int _toldOf, _heard, _seen;

        void Start()
        {
            if (Presenting && Rules.MasterVolume > 0f) SoundBank.Prepare();
            if (!Application.isEditor) Log(FormattableString.Invariant($"volume={Rules.MasterVolume:F2} effects={(Rules.Effects ? "on" : "off")} kick={Rules.KickStrength:F2} shown={(Presenting ? "yes" : "no (batch mode)")}"));
        }

        static void Log(string message) => Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", "[PhazelessFeedback] " + message);

        void OnEnable()
        {
            MoveCues.Happened += OnMoveCue;
            PerkCues.Happened += OnPerkCue;
            Phazeless.AI.EnemyCues.Raised += OnCue;
            PlayerController.KickPressedHere += OnLocalKick;
        }

        void OnDisable()
        {
            MoveCues.Happened -= OnMoveCue;
            PerkCues.Happened -= OnPerkCue;
            Phazeless.AI.EnemyCues.Raised -= OnCue;
            PlayerController.KickPressedHere -= OnLocalKick;
            HitStop.End();
        }

        // ------------------------------------------------------------------ the kick, slams, hazards

        /// <summary>
        /// A co-op client's own kick: heard the frame it is pressed, before the host has done it (its
        /// body is the host's, a moment behind). Offline and on the host the move itself tells (OnMoveCue).
        /// </summary>
        void OnLocalKick(PlayerController who) => LocalPress(who, SoundKind.SwingLight, 0.3f);

        void LocalPress(PlayerController who, SoundKind sound, float strength)
        {
            if (who == null || who.ApplyLocally || who.gameObject.scene != gameObject.scene) return;
            var h = who.GetComponent<Health>();
            if (h == null || h.Ragdoll == null || h.Ragdoll.Parts == null) return;
            var at = h.Ragdoll.Pelvis.transform.position;
            _told.Add(new Told { Sound = sound, Point = at, Strength = strength, Ground = h.Ragdoll, Due = Time.timeAsDouble });
        }

        void OnMoveCue(MoveCue c)
        {
            var whose = c.On != null ? c.On : c.By;
            if (whose == null || whose.gameObject.scene != gameObject.scene || whose.Ragdoll == null) return;
            var me = LocalPlayer;
            bool mine = me != null && (c.By == me || c.On == me);
            switch (c.Kind)
            {
                case MoveCueKind.Kick:
                    Tell(whose, new Told { Sound = SoundKind.SwingLight, Point = c.Point, Strength = 0.3f });
                    break;
                case MoveCueKind.KickLanded:
                    // The blow's own sound comes with its damage; this is the weight behind it.
                    Tell(whose, new Told { Sound = SoundKind.FleshBlunt, Point = c.Point, Strength = Mathf.Max(0.5f, c.Strength), Way = c.Way, Particles = ParticleKind.Dust, KickStrength = 0.55f, KickIf = c.On, OrIf = c.By }, 0.02f);
                    if (mine && Rules.Effects) HitStop.Request(HitStop.Kick);
                    break;
                case MoveCueKind.Slam:
                case MoveCueKind.BodyHit:
                    Tell(whose, new Told { Sound = SoundKind.Fall, Point = c.Point, Strength = c.Strength, Way = c.Way, Particles = ParticleKind.Dust, KickStrength = Mathf.Lerp(0.4f, 1f, c.Strength), KickIf = c.On, OrIf = c.By }, 0.03f);
                    if (Rules.Effects && (mine || (c.Kind == MoveCueKind.Slam && c.Strength > 0.5f))) HitStop.Request(HitStop.Slam);
                    break;
                case MoveCueKind.CrateHit:
                    Tell(whose, new Told { Sound = SoundKind.Wood, Point = c.Point, Strength = c.Strength, Way = c.Way, Particles = ParticleKind.Chips, KickStrength = 0.4f, KickIf = c.On, OrIf = c.By });
                    break;
                case MoveCueKind.Spikes:
                    Tell(whose, new Told { Sound = SoundKind.Scrape, Point = c.Point, Strength = c.Strength, Particles = ParticleKind.Drops, Way = Vector3.up, KickStrength = 0.6f, KickIf = c.On });
                    if (mine && Rules.Effects) HitStop.Request(HitStop.Kick);
                    break;
                case MoveCueKind.Fire:
                    Tell(whose, new Told { Sound = SoundKind.ItemDrop, Point = c.Point, Strength = c.Strength, Particles = ParticleKind.Sparks, Way = Vector3.up });
                    break;
                case MoveCueKind.Burst:
                    Tell(whose, new Told { Sound = SoundKind.Fall, Point = c.Point, Strength = 1f, Particles = ParticleKind.Dust, Way = Vector3.up, KickStrength = 0.8f, KickIf = me });
                    break;
            }
        }

        // ------------------------------------------------------------------ a run's cards

        static readonly Color CritGold = new Color(1f, 0.8f, 0.2f), HealGreen = new Color(0.35f, 1f, 0.45f), CleaveRose = new Color(1f, 0.45f, 0.75f);

        /// <summary>Card effects shown here so far (tests).</summary>
        public int PerksShown { get; private set; }

        /// <summary>
        /// What a run's card did: each with a sound and something seen, so the player notices it
        /// firing. The same on a co-op client, which is told by the host (NetCharacter).
        /// </summary>
        void OnPerkCue(PerkCue c)
        {
            var whose = c.On != null ? c.On : c.By;
            if (this == null || whose == null || whose.gameObject.scene != gameObject.scene || whose.Ragdoll == null || whose.Ragdoll.Parts == null) return;
            PerksShown++;
            var me = LocalPlayer;
            bool mine = me != null && (c.By == me || c.On == me);
            bool effects = Presenting && Rules.Effects;
            switch (c.Kind)
            {
                case PerkCueKind.Crit:
                    // A ring of steel over the blow's own sound, sparks, a gold flash and a short stop.
                    Tell(whose, new Told { Sound = SoundKind.BladeOnBlade, Point = c.Point, Strength = 1f, Particles = ParticleKind.Sparks, Way = Vector3.up, KickStrength = 0.6f, KickIf = c.By, OrIf = c.On });
                    if (effects) CueGlint.Show(transform, transform.InverseTransformPoint(c.Point), CritGold, 0.22f, 0.35f);
                    if (mine && Rules.Effects) HitStop.Request(HitStop.HeavyBlow);
                    break;
                case PerkCueKind.Smite:
                    Tell(whose, new Told { Sound = SoundKind.GuardBroken, Point = c.Point, Strength = 0.8f, Particles = ParticleKind.Sparks, Way = Vector3.up });
                    if (effects) CueGlint.Show(transform, transform.InverseTransformPoint(c.Point), new Color(1f, 0.95f, 0.6f), 0.3f, 0.5f);
                    break;
                case PerkCueKind.Lightning:
                    // Thunder: a heavy fall and a crack, at once; the bolt and its light.
                    Tell(whose, new Told { Sound = SoundKind.Fall, Point = c.Point, Strength = 1f, Particles = ParticleKind.Sparks, Way = Vector3.up, KickStrength = 0.8f, KickIf = me });
                    Tell(whose, new Told { Sound = SoundKind.GuardBroken, Point = c.Point, Strength = 1f });
                    if (effects) LightningBolt.Show(transform, c.Point);
                    if (Rules.Effects && mine) HitStop.Request(HitStop.Slam);
                    break;
                case PerkCueKind.FollowUp:
                    Tell(whose, new Told { Sound = SoundKind.SwingMedium, Point = c.Point, Strength = 0.7f });
                    if (effects && whose.TryGetComponent<SwordArmController>(out var arm) && arm.Sword != null && !arm.EmptyHanded)
                        CueGlint.Show(arm.Sword.transform, new Vector3(0f, 0f, arm.Sword.Length * 0.92f), Color.white, 0.25f, 0.16f);
                    break;
                case PerkCueKind.RiposteReady:
                    Tell(whose, new Told { Sound = SoundKind.BladeOnBlade, Point = c.Point, Strength = 0.4f });
                    if (effects && whose.TryGetComponent<SwordArmController>(out var guard) && guard.Sword != null && !guard.EmptyHanded)
                        CueGlint.Show(guard.Sword.transform, new Vector3(0f, 0f, guard.Sword.Length * 0.92f), CritGold, PerkTuning.RiposteSeconds, 0.18f);
                    break;
                case PerkCueKind.Cleave:
                    Tell(whose, new Told { Sound = SoundKind.FleshCut, Point = c.Point, Strength = 0.9f, Particles = ParticleKind.Drops, Way = Vector3.up });
                    if (effects) CueGlint.Show(transform, transform.InverseTransformPoint(c.Point), CleaveRose, 0.25f, 0.4f);
                    break;
                case PerkCueKind.Sweep:
                    Tell(whose, new Told { Sound = SoundKind.Fall, Point = c.Point, Strength = 0.7f, Particles = ParticleKind.Dust, Way = Vector3.up });
                    break;
                case PerkCueKind.StanceChanged:
                {
                    // The blade lights up in the stance's colour; a short ring of steel.
                    var s = (Stance)Mathf.Clamp(Mathf.RoundToInt(c.Value), 0, StanceTuning.Count - 1);
                    Tell(whose, new Told { Sound = SoundKind.BladeOnBlade, Point = c.Point, Strength = 0.35f });
                    if (effects && whose.TryGetComponent<SwordArmController>(out var held) && held.Sword != null && !held.EmptyHanded)
                        CueGlint.Show(held.Sword.transform, new Vector3(0f, 0f, held.Sword.Length * 0.6f), StanceTuning.Colour(s), 0.5f, 0.3f);
                    break;
                }
                case PerkCueKind.Charge:
                    // Sparks at the tip, more of them as the charge grows.
                    Tell(whose, new Told { Sound = SoundKind.BladeOnBlade, Point = c.Point, Strength = 0.2f + 0.15f * c.Value, Particles = ParticleKind.Sparks, Way = Vector3.up });
                    if (effects && whose.TryGetComponent<SwordArmController>(out var charged) && charged.Sword != null && !charged.EmptyHanded)
                        CueGlint.Show(charged.Sword.transform, new Vector3(0f, 0f, charged.Sword.Length * 0.92f), StanceTuning.Colour(Stance.Storm), 0.35f, 0.1f + 0.06f * c.Value);
                    break;
                case PerkCueKind.Flourish:
                    Tell(whose, new Told { Sound = SoundKind.SwingMedium, Point = c.Point, Strength = 0.9f });
                    if (effects) CueGlint.Show(transform, transform.InverseTransformPoint(c.Point), CritGold, 0.3f, 0.25f, ring: true);
                    break;
                case PerkCueKind.Tempest:
                    // A wave on the floor round the one struck.
                    Tell(whose, new Told { Sound = SoundKind.Fall, Point = c.Point, Strength = 1f, Particles = ParticleKind.Dust, Way = Vector3.up, KickStrength = 0.7f, KickIf = me });
                    if (effects) CueGlint.Show(transform, transform.InverseTransformPoint(c.Point), StanceTuning.Colour(Stance.Storm), 0.45f, PathTuning.TempestRadius, ring: true);
                    break;
                case PerkCueKind.Execution:
                    Tell(whose, new Told { Sound = SoundKind.GuardBroken, Point = c.Point, Strength = 0.9f, Particles = ParticleKind.Drops, Way = Vector3.up });
                    if (effects && c.By != null && c.By.Ragdoll != null)
                        CueGlint.Show(c.By.Ragdoll.Part(BodyPartId.Chest).transform, Vector3.zero, StanceTuning.Colour(Stance.Heavy), 0.5f, 0.7f, ring: true);
                    break;
                case PerkCueKind.Heal:
                case PerkCueKind.SecondWind:
                {
                    var chest = whose.Ragdoll.Part(BodyPartId.Chest).transform;
                    bool big = c.Kind == PerkCueKind.SecondWind;
                    Tell(whose, new Told { Sound = big ? SoundKind.GuardBroken : SoundKind.PickUp, Point = chest.position, Strength = big ? 1f : 0.6f });
                    if (effects) CueGlint.Show(chest, Vector3.zero, HealGreen, big ? 0.6f : 0.35f, big ? 0.9f : 0.45f, ring: big);
                    break;
                }
            }
        }

        void OnDestroy()
        {
            if (!Application.isEditor) Log($"told of {_toldOf} events, {_heard} heard, {_seen} seen");
            foreach (var w in _watched) LetGo(w);
            _watched.Clear();
            Particles?.Dispose();
            if (Kick != null) Destroy(Kick);
        }

        /// <summary>The health of the character this machine's camera follows.</summary>
        public Health LocalPlayer => Camera != null && Camera.Target != null ? Camera.Target.GetComponentInParent<Health>() : null;

        void LateUpdate()
        {
            HitStop.Tick();
            float dt = Time.deltaTime;
            FindCharacters();
            if (dt > 0f)
            {
                foreach (var w in _watched) Watch(w, dt);
                WatchItems(dt);
            }
            WatchDoors();

            double now = Time.timeAsDouble;
            for (int i = 0; i < _told.Count; i++)
            {
                if (_told[i].Due > now) continue;
                var t = _told[i];
                _told.RemoveAt(i--);
                if (t.On is object)
                {
                    if (t.On == null) continue; // gone in the meantime
                    t.Point = t.On.position;
                }
                Show(in t);
            }
        }

        // ------------------------------------------------------------------ characters

        void FindCharacters()
        {
            foreach (var w in _watched) w.Seen = false;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var health = all[i];
                if (health == null || health.gameObject.scene != gameObject.scene || health.Ragdoll == null || health.Ragdoll.Parts == null) continue;
                Watched found = null;
                foreach (var w in _watched) if (w.Health == health) { found = w; break; }
                if (found == null) _watched.Add(found = TakeUp(health));
                found.Seen = true;
            }
            for (int i = _watched.Count - 1; i >= 0; i--)
            {
                if (_watched[i].Seen) continue;
                LetGo(_watched[i]);
                _watched.RemoveAt(i);
            }
        }

        Watched TakeUp(Health health)
        {
            var w = new Watched { Health = health };
            w.OnDamaged = (hit, final) => Blow(w, in hit, final);
            w.OnDied = () => Died(w);
            w.OnClashed = clash => Clash(w, in clash);
            health.Damaged += w.OnDamaged;
            health.Died += w.OnDied;
            return w;
        }

        static void LetGo(Watched w)
        {
            if (w.Health is object)
            {
                w.Health.Damaged -= w.OnDamaged;
                w.Health.Died -= w.OnDied;
            }
            if (w.Sword is object) w.Sword.Clashed -= w.OnClashed;
        }

        static EnemyKind? KindOf(Health health) => health.Ragdoll != null ? health.Ragdoll.Enemy : null;

        // Called from within the physics step: write it down, nothing else.
        void Blow(Watched w, in HitInfo hit, float final)
        {
            var kindOf = KindOf(w.Health);
            bool bone = kindOf.HasValue && Enemies.Of(kindOf.Value).Bony;
            SoundKind sound;
            switch (hit.Type)
            {
                case DamageType.Blunt: sound = bone ? SoundKind.BoneBlunt : SoundKind.FleshBlunt; break;
                case DamageType.Piercing: sound = bone ? SoundKind.BonePierce : SoundKind.FleshPierce; break;
                default: sound = bone ? SoundKind.BoneCut : SoundKind.FleshCut; break; // (FreeAim does not say: it is a sword)
            }
            var armour = w.Health.TryGetComponent<Armour>(out var worn) ? worn.Over(hit.Part) : null;
            var attacker = hit.Attacker != null ? hit.Attacker.GetComponent<Health>() : null;
            var from = attacker != null && attacker.Ragdoll != null ? hit.Point - attacker.Ragdoll.Pelvis.transform.position : Vector3.zero;
            from.y = 0f;
            // (On armour, how hard it was struck, not what got through: a full cut on mail is a hard blow.)
            float strength = Mathf.Clamp01(SoundRules.Struck(final, armour, hit.Type) / FullDamage);
            Tell(w.Health, new Told
            {
                Sound = sound, Point = hit.Point, Way = from.normalized, Strength = strength, Struck = w.Health, Piece = armour, By = attacker,
                Particles = bone ? ParticleKind.Chips : ParticleKind.Drops,
                KickStrength = final < HardDamage ? 0f : Mathf.Lerp(0.35f, 1f, Mathf.InverseLerp(HardDamage, FullDamage, final)),
                KickIf = w.Health, OrIf = attacker,
            });
            // A heavy blow that the local player struck or took: the world stands still a moment.
            if (final >= FullDamage * 0.7f)
            {
                var me = LocalPlayer;
                if (me != null && (w.Health == me || attacker == me) && Rules.Effects) HitStop.Request(HitStop.HeavyBlow);
            }
        }

        /// <summary>The weapon of somebody else's (not <paramref name="not"/>'s) that is nearest this point, within <see cref="WeaponReach"/>: what struck, or what the blade met.</summary>
        WeaponSpec WeaponNear(Health not, Vector3 point)
        {
            WeaponSpec best = null;
            float nearest = WeaponReach;
            foreach (var o in _watched)
            {
                if (o.Health == not || o.Sword == null) continue;
                var grip = o.Sword.transform.position;
                var along = o.Sword.TipPosition - grip;
                float t = Mathf.Clamp01(Vector3.Dot(point - grip, along) / Mathf.Max(1e-6f, along.sqrMagnitude));
                float far = Vector3.Distance(point, grip + t * along);
                if (far < nearest) { nearest = far; best = o.Sword.Spec; }
            }
            return best;
        }

        void Died(Watched w)
        {
            var kind = KindOf(w.Health);
            if (kind == null) return;
            Tell(w.Health, new Told
            {
                Sound = Enemies.Of(kind.Value).Bony ? SoundKind.SkeletonDeath : SoundKind.GhoulDeath,
                On = w.Health.Ragdoll.Part(BodyPartId.Chest).transform, Strength = 1f,
            }, 0.12f);
        }

        void Clash(Watched w, in ClashInfo clash)
        {
            float strength = Mathf.InverseLerp(3f, 16f, clash.Speed);
            Tell(w.Health, new Told
            {
                Sound = clash.OnShield ? SoundKind.OnShield : clash.Bare ? SoundKind.FleshBlunt : clash.Wood ? SoundKind.Wood : SoundKind.BladeOnBlade,
                Point = clash.Point, Strength = strength, Clash = true, Owner = w.Health, Own = w.Sword != null ? w.Sword.Spec : null,
                OnShield = clash.OnShield, Steel = !clash.OnShield && !clash.Bare && !clash.Wood, Speed = clash.Speed,
                Particles = clash.Bare || clash.Wood ? ParticleKind.None : ParticleKind.Sparks,
            });
            if (clash.BrokeGuard) Tell(w.Health, new Told { Sound = SoundKind.GuardBroken, Point = clash.Point, Strength = 1f }, 0.05f);
        }

        /// <summary>(What comes of a blow follows it by a moment: two loud sounds that begin together are one, too loud for the loudspeaker.)</summary>
        void Tell(Health whose, Told what, float after = 0f)
        {
            what.Ground = whose.Ragdoll;
            what.Due = Time.timeAsDouble + after + (whose.IsReplica ? ReplicaDelay : 0f);
            _told.Add(what);
        }

        void Watch(Watched w, float dt)
        {
            var body = w.Health.Ragdoll;
            if (w.Arm == null) w.Arm = w.Health.GetComponent<SwordArmController>();
            var sword = w.Arm != null ? w.Arm.Sword : null;
            if (!ReferenceEquals(sword, w.Sword))
            {
                if (w.Sword is object) w.Sword.Clashed -= w.OnClashed;
                if (sword != null)
                {
                    sword.Clashed += w.OnClashed;
                    // What it had at first, or takes up again after its death, it has not picked up.
                    if (w.Sword is object && w.Loadout != w.Arm.Loadout && TookSomething(w.Loadout, w.Arm.Loadout))
                        Now(SoundKind.PickUp, sword.transform.position, 0.6f);
                    w.Loadout = w.Arm.Loadout;
                }
                w.Sword = sword;
                w.Placed = false;
            }
            else if (sword != null && w.Loadout != w.Arm.Loadout)
            {
                if (TookSomething(w.Loadout, w.Arm.Loadout)) Now(SoundKind.PickUp, sword.transform.position, 0.6f);
                w.Loadout = w.Arm.Loadout;
            }

            var outfit = Armour.WornBy(w.Health);
            if (w.Outfit.HasValue && w.Outfit.Value != outfit && ((outfit.Body.HasValue && outfit.Body != w.Outfit.Value.Body) || (outfit.Head.HasValue && outfit.Head != w.Outfit.Value.Head)))
                Now(SoundKind.PickUp, body.Pelvis.transform.position, 0.6f);
            w.Outfit = outfit;

            var pelvis = body.Pelvis.transform.position;
            var tip = sword != null ? sword.TipPosition : pelvis;
            var left = body.Part(BodyPartId.FootL).transform.position;
            var right = body.Part(BodyPartId.FootR).transform.position;
            var moved = pelvis - w.Pelvis;
            // Just here, or put somewhere else: nothing can be told from that.
            if (w.Placed && moved.magnitude < 25f * dt + 0.2f)
            {
                if (sword != null && !w.Arm.EmptyHanded && !body.IsLimp)
                {
                    // Where the arm runs here, the blade's own velocity (the same at any frame rate: between two
                    // physics steps a frame sees no movement); a copy of another peer's only moves from frame to frame.
                    bool own = w.Arm.isActiveAndEnabled && sword.Body != null && !sword.Body.isKinematic;
                    Swing(w, own ? sword.TipVelocity - body.Pelvis.linearVelocity : ((tip - w.Tip) - moved) / dt, tip, dt);
                }
                else w.Ear.Hear(null, Vector3.zero, 1f, dt, out _);
                Fall(w, body, -moved.y / dt, dt);
                moved.y = 0f;
                float pace = moved.magnitude / dt;
                Step(w, body, 0, left, pace, dt);
                Step(w, body, 1, right, pace, dt);
            }
            w.Placed = true;
            w.Pelvis = pelvis;
            w.Tip = tip;
            w.Foot[0] = left;
            w.Foot[1] = right;
        }

        static bool TookSomething(Loadout before, Loadout after) =>
            (before.Weapon() != after.Weapon() && !Weapons.Of(after.Weapon()).Nothing) || (after.HasShield() && !before.HasShield());

        // Only real attacks are heard in the air (SwingEar).
        void Swing(Watched w, Vector3 velocity, Vector3 tip, float dt)
        {
            float mass = w.Sword.Spec != null ? w.Sword.Spec.Mass : 1.2f;
            if (!w.Ear.Hear(w.Arm, velocity, mass, dt, out float strength)) return;
            Now(mass < 0.8f ? SoundKind.SwingLight : mass < 1.8f ? SoundKind.SwingMedium : SoundKind.SwingHeavy, tip, strength);
        }

        void Fall(Watched w, ActiveRagdoll body, float down, float dt)
        {
            float height = body.HeightAboveGround;
            if (!body.HasGround) return;
            w.DownSpeed = Mathf.Max(down, Mathf.MoveTowards(w.DownSpeed, 0f, 6f * dt));
            if (height > 0.62f) w.Up = true;
            else if (w.Up && height < 0.4f && body.IsLimp)
            {
                w.Up = false;
                var at = new Vector3(w.Pelvis.x, body.GroundPoint.y, w.Pelvis.z);
                Now(SoundKind.Fall, at, Mathf.InverseLerp(0.3f, 3.5f, w.DownSpeed), ParticleKind.Dust);
            }
        }

        void Step(Watched w, ActiveRagdoll body, int foot, Vector3 at, float pace, float dt)
        {
            var moved = at - w.Foot[foot];
            float speed = moved.magnitude / dt;
            w.SinceStep[foot] += dt;
            if (body.IsLimp || !body.IsGrounded) { w.Stepping[foot] = false; return; }
            if (speed > 1.1f) w.Stepping[foot] = true;
            else if (w.Stepping[foot] && speed < 0.55f)
            {
                w.Stepping[foot] = false;
                if (w.SinceStep[foot] < 0.18f) return;
                w.SinceStep[foot] = 0f;
                Now(SoundKind.Footstep, at, Mathf.InverseLerp(0.3f, 5f, pace));
            }
        }

        // ------------------------------------------------------------------ the floor

        void WatchItems(float dt)
        {
            var field = Run != null ? Run.Items : null;
            if (field != _field)
            {
                _field = field;
                _items.Clear();
            }
            if (field == null) return;
            foreach (var f in _items.Values) f.Seen = false;
            for (int i = 0; i < field.Items.Count; i++)
            {
                var item = field.Items[i];
                if (item == null) continue;
                if (!_items.TryGetValue(item.Id, out var f))
                {
                    if (!item.Shown) continue;
                    // One that lies there when it is first seen fell when nobody was here.
                    _items[item.Id] = f = new Falling { At = item.Center, Landed = item.AtRest };
                }
                f.Seen = true;
                if (f.Landed) continue;
                float down = (f.At.y - item.Center.y) / dt;
                f.At = item.Center;
                f.Fastest = Mathf.Max(f.Fastest, down);
                if (!item.AtRest && !(f.Fastest > 0.8f && down < 0.4f * f.Fastest)) continue;
                f.Landed = true;
                if (item.Kind == ItemKind.Shield) Now(SoundKind.OnShield, item.Center, 0.25f);
                else if (Armours.Of(item.Kind) is ArmourSpec piece) Now(SoundRules.OnArmour(piece, false), item.Center, 0f); // cloth thuds, mail jingles, plate knocks
                else Now(SoundKind.ItemDrop, item.Center, Mathf.InverseLerp(0.5f, 5f, f.Fastest));
            }
            _goneItems.Clear();
            foreach (var pair in _items) if (!pair.Value.Seen) _goneItems.Add(pair.Key);
            foreach (var id in _goneItems) _items.Remove(id);
        }

        void WatchDoors()
        {
            var floor = Run != null ? Run.World : null;
            if (floor != _floor)
            {
                _floor = floor;
                _doors.Clear();
                if (floor != null) foreach (var door in floor.Doors) _doors.Add(door.IsOpen);
            }
            if (floor == null) return;
            for (int i = 0; i < floor.Doors.Count && i < _doors.Count; i++)
            {
                var door = floor.Doors[i];
                if (door == null || door.IsOpen == _doors[i]) continue;
                _doors[i] = door.IsOpen;
                if (door.Openness == (door.IsOpen ? 1f : 0f)) continue; // it did not move: it was so already
                Now(SoundKind.Door, door.transform.position, 0.7f);
            }
        }

        // ------------------------------------------------------------------ what comes of it

        /// <summary>How loud each is at its strongest: chosen from how much there is in the samples, so that steps are the quietest.</summary>
        public static float LoudnessOf(SoundKind kind)
        {
            switch (kind)
            {
                case SoundKind.Footstep: return 0.07f;
                case SoundKind.SwingLight: return 0.1f;
                case SoundKind.SwingMedium: return 0.13f;
                case SoundKind.SwingHeavy: return 0.2f;
                case SoundKind.Scrape: return 0.45f;
                case SoundKind.OnPadding: return 0.75f;
                case SoundKind.OnMail: return 0.85f;
                case SoundKind.OnPlate: return 0.9f;
                case SoundKind.PickUp: return 0.3f;
                case SoundKind.ItemDrop: return 0.55f;
                case SoundKind.Door: return 0.5f;
                case SoundKind.Fall: return 0.6f;
                case SoundKind.FleshBlunt: return 0.75f;
                case SoundKind.FleshPierce: return 0.75f;
                // (Blade on blade and on a shaft are recorded: sharp and short, they are as loud as anything is.)
                default: return 1f;
            }
        }

        void Now(SoundKind sound, Vector3 point, float strength, ParticleKind particles = ParticleKind.None) =>
            Show(new Told { Sound = sound, Point = point, Strength = Mathf.Clamp01(strength), Particles = particles });

        /// <summary>What a blow or a clash is, decided now (see <see cref="Told.Struck"/>).</summary>
        Told Decided(Told t)
        {
            if (t.Struck is object)
            {
                // (Or, if no weapon is there, the striker's, where it is known: a player's, or anybody's on the host.)
                var weapon = t.Struck != null ? WeaponNear(t.Struck, t.Point) : null;
                if (weapon == null && t.By != null && t.By.TryGetComponent<SwordArmController>(out var arm)) weapon = Weapons.Of(arm.Loadout.Weapon());
                bool bare = weapon != null && weapon.Nothing;
                // On armour it is the armour that is heard, whatever is under it; steel rings and sparks, but not under a fist.
                if (t.Piece != null)
                {
                    t.Sound = SoundRules.OnArmour(t.Piece, bare);
                    if (t.Piece.Metal && !bare) t.Particles = ParticleKind.Sparks;
                }
                t.Force = SoundSynth.ForceOf(t.Strength, SoundRules.IsHeavy(weapon));
            }
            else if (t.Owner is object)
                t.Force = SoundSynth.ForceOf(t.Strength, SoundRules.IsHeavy(t.Own) || (!t.OnShield && t.Owner != null && SoundRules.IsHeavy(WeaponNear(t.Owner, t.Point))));
            return t;
        }

        void Show(in Told told)
        {
            var rules = Rules;
            var t = Decided(told);
            var sound = t.Sound;
            bool merged = false;
            if (t.Clash)
            {
                var chained = _clashes.Next(t.Due, t.Point, t.Steel, t.Speed);
                merged = chained == ClashChain.Outcome.Merged;
                if (chained == ClashChain.Outcome.Scrape) sound = SoundKind.Scrape;
            }
            var force = SoundSynth.IsStruck(sound) ? t.Force : Force.Firm;
            var e = new FeedbackEvent { Sound = sound, Point = t.Point, Strength = t.Strength, Particles = t.Particles, Force = force, Merged = merged };
            // (Drawn whether they are used or not: the switches do not change the variants.)
            e.Variant = _dice.Below(SoundSynth.Variants);
            e.Pitch = _dice.Around(1f, 0.06f);
            e.Loud = LoudnessOf(sound) * rules.MasterVolume * Mathf.Lerp(0.35f, 1f, t.Strength);
            if (Presenting)
            {
                if (rules.MasterVolume > 0f && !merged)
                {
                    var me = LocalPlayer;
                    e.Muffled = me != null && me.Ragdoll != null && SoundRules.WallBetween(Run, me.Ragdoll.Pelvis.transform.position, t.Point);
                    if (Voices == null) Voices = new FeedbackVoices(transform, rules.Voices);
                    e.Heard = Voices.Play(sound, e.Variant, force, t.Point, e.Loud, e.Pitch, e.Muffled, out _);
                }
                if (rules.Effects)
                {
                    if (t.Particles != ParticleKind.None && !merged) // (the other report of it has thrown them)
                    {
                        if (Particles == null) Particles = new FeedbackParticles(transform);
                        e.Emitted = Particles.Emit(t.Particles, t.Point, t.Way, t.Strength, ref _dice, t.Ground != null && t.Ground.HasGround ? t.Ground.GroundPoint.y : float.NegativeInfinity);
                    }
                    if (t.KickStrength > 0f && Camera != null)
                    {
                        var me = LocalPlayer;
                        if (me != null && (t.KickIf == me || t.OrIf == me))
                        {
                            if (Kick == null) Kick = Camera.gameObject.AddComponent<CameraKick>();
                            Kick.Kick(t.Way, t.KickStrength, rules.KickStrength);
                        }
                    }
                }
            }
            _toldOf++;
            if (e.Heard) _heard++;
            if (e.Emitted > 0) _seen++;
            Happened?.Invoke(e);
        }
    }
}
