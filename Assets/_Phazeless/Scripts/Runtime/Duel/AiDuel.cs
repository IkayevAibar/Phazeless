using System.Collections.Generic;
using System.Globalization;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Core;
using Phazeless.Dungeon;
using UnityEngine;

namespace Phazeless.Duel
{
    /// <summary>Who thinks for a fighter of an <see cref="AiDuel"/>. Nothing here is a new AI.</summary>
    public enum DuelFighter
    {
        /// <summary>The enemy: <see cref="SkeletonBrain"/>, with a skeleton's health.</summary>
        Skeleton,
        /// <summary>A player's body played by <see cref="DungeonAutopilot"/>, with a player's health.</summary>
        Autopilot,
        /// <summary>The other enemy: the same brain with a ghoul's numbers and body.</summary>
        Ghoul,
        /// <summary>The boss of the run's last floor (EnemyKind.Warden), in what it always wears unless the duel says otherwise.</summary>
        Warden,
        /// <summary>«Громила» (EnemyKind.Brute).</summary>
        Brute,
    }

    public enum DuelOutcome
    {
        Running,
        LeftWins,
        RightWins,
        /// <summary>Nobody was dead when the time was up.</summary>
        DrawOnTime,
        /// <summary>Both died in the same step.</summary>
        DrawBothDead,
    }

    /// <summary>One side of a duel and what it has done so far.</summary>
    public sealed class DuelSide
    {
        public DuelFighter Kind;
        public Loadout Loadout;
        public GameObject Body;
        public ActiveRagdoll Ragdoll;
        public Health Health;
        public SwordArmController Arm;
        public SkeletonBrain Brain;

        /// <summary>Committed mode: swings begun, by <see cref="SwingKind"/>.</summary>
        public readonly int[] Swings = new int[System.Enum.GetValues(typeof(SwingKind)).Length];
        /// <summary>Times the arm went into an attack (Committed: swings; FreeAim: presses, not the cuts made while it is held).</summary>
        public int Attacks;
        public int Hits;
        public float Damage;
        /// <summary>Committed mode: opponent's swings it raised its sword against, and blows that landed on its sword.</summary>
        public int Parries, Blocked;
        /// <summary>Times it went limp without dying.</summary>
        public int Knockdowns;

        // For spotting what should not happen.
        public float LowestPelvis = float.PositiveInfinity, HighestPelvis = float.NegativeInfinity;
        /// <summary>The furthest its pelvis was from the middle of the arena along x or z.</summary>
        public float FurthestOut;
        /// <summary>Degrees its pelvis turned about the vertical in all.</summary>
        public float Turned;
        /// <summary>Seconds on its feet (not limp) with the trunk leaning over 45 degrees.</summary>
        public float LeaningSeconds;

        internal int LastSwing;
        internal bool WasAttacking, WasLimp;
        internal float LastYaw;
    }

    /// <summary>
    /// Two AI fighters, one arena, one referee. Builds the arena and both bodies from the
    /// components the game uses, lets them fight through their intents, and calls the result:
    /// one side dead, both dead in the same step, or a draw when the time is up.
    ///
    /// <see cref="Seed"/> decides where exactly they start and the skeletons' own dice. It does
    /// not decide the fight: the physics and the frame times are the machine's, so the same seed
    /// may end differently another time.
    ///
    /// The two are on hostile sides (the left one the players', the right one the undead),
    /// whatever they are, so that blades hurt and brains look for each other.
    /// </summary>
    [DefaultExecutionOrder(200)] // after the bodies have had their step
    [DisallowMultipleComponent]
    public sealed class AiDuel : MonoBehaviour
    {
        /// <summary>Edge of the square arena, metres; its walls stand just outside.</summary>
        public const float ArenaSize = 14f;
        public const float DefaultTimeLimit = 120f;

        public int Seed { get; private set; }
        public float TimeLimit { get; private set; }
        public DuelSide Left { get; private set; }
        public DuelSide Right { get; private set; }
        public DuelOutcome Outcome { get; private set; }
        public bool IsOver => Outcome != DuelOutcome.Running;
        /// <summary>Simulated seconds fought.</summary>
        public float Seconds { get; private set; }
        /// <summary>The longest time in which neither side began an attack, and the closest they came.</summary>
        public float LongestLull { get; private set; }
        public float ClosestDistance { get; private set; } = float.PositiveInfinity;

        float _lull;

        static string F(float v, string format = "F1") => v.ToString(format, CultureInfo.InvariantCulture);

        /// <summary>The arena, around this transform's position, and the two fighters in it. The fight begins at once.</summary>
        public static AiDuel Create(Vector3 center, DuelFighter left, DuelFighter right, int seed, float timeLimit = DefaultTimeLimit,
            Loadout leftLoadout = Loadout.Sword, Loadout rightLoadout = Loadout.Sword, Outfit leftOutfit = default, Outfit rightOutfit = default)
        {
            var go = new GameObject($"Duel {left} vs {right}, seed {seed}");
            go.transform.position = center;
            var duel = go.AddComponent<AiDuel>();
            duel.Seed = seed;
            duel.TimeLimit = timeLimit;
            duel.BuildArena();
            Physics.SyncTransforms(); // or the first ground probe finds no floor

            // Its own numbers: where they start, the same for the same seed in either combat mode.
            var dice = new System.Random(seed);
            float Next(float from, float to) => from + (float)dice.NextDouble() * (to - from);
            float half = Next(1.6f, 2.4f);
            var leftAt = new Vector3(-half, 0f, Next(-0.5f, 0.5f));
            var rightAt = new Vector3(half, 0f, Next(-0.5f, 0.5f));
            duel.Left = duel.BuildFighter(left, leftLoadout, Faction.Players, leftAt, 90f + Next(-25f, 25f), dice.Next(1, 1 << 20), false);
            duel.Right = duel.BuildFighter(right, rightLoadout, Faction.Undead, rightAt, -90f + Next(-25f, 25f), dice.Next(1, 1 << 20), true);
            if (!leftOutfit.Nothing) Armour.On(duel.Left.Body).Wear(leftOutfit);
            if (!rightOutfit.Nothing) Armour.On(duel.Right.Body).Wear(rightOutfit);
            Physics.SyncTransforms();
            return duel;
        }

        void BuildArena()
        {
            bool dark = Phazeless.Looks.Look.DarkOn;
            var floor = dark ? Phazeless.Looks.KayKit.Plain(new Color(0.62f, 0.6f, 0.57f), Phazeless.Looks.KayKit.Surface.Stone) : RuntimeMaterials.Create(new Color(0.42f, 0.40f, 0.37f));
            var wall = dark ? Phazeless.Looks.KayKit.Plain(new Color(0.5f, 0.48f, 0.46f), Phazeless.Looks.KayKit.Surface.Stone) : RuntimeMaterials.Create(new Color(0.30f, 0.29f, 0.28f));
            if (dark)
            {
                // Real cobbles and brick (Poly Haven) where they can be had.
                floor = Phazeless.Looks.PolyHaven.For(Phazeless.Looks.PolyHaven.Use.Floor) ?? floor;
                wall = Phazeless.Looks.PolyHaven.For(Phazeless.Looks.PolyHaven.Use.Wall) ?? wall;
            }
            const float size = ArenaSize, height = 1.2f, thick = 0.5f, off = size * 0.5f + thick * 0.5f;
            if (dark) Torches(off, wall);
            Box("Floor", new Vector3(0f, -0.25f, 0f), new Vector3(size + 2f * thick, 0.5f, size + 2f * thick), floor);
            Box("Wall N", new Vector3(0f, height * 0.5f, off), new Vector3(size + 2f * thick, height, thick), wall);
            Box("Wall S", new Vector3(0f, height * 0.5f, -off), new Vector3(size + 2f * thick, height, thick), wall);
            Box("Wall E", new Vector3(off, height * 0.5f, 0f), new Vector3(thick, height, size + 2f * thick), wall);
            Box("Wall W", new Vector3(-off, height * 0.5f, 0f), new Vector3(thick, height, size + 2f * thick), wall);
        }

        /// <summary>The dark look: a stone post in each corner with a torch on its inner side; only looks (no collider).</summary>
        void Torches(float off, Material stone)
        {
            for (int i = 0; i < 4; i++)
            {
                var corner = new Vector3(i == 0 || i == 3 ? -off : off, 0f, i < 2 ? -off : off);
                var post = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Object.DestroyImmediate(post.GetComponent<Collider>());
                post.name = "Torch Post";
                post.transform.SetParent(transform, false);
                post.transform.localPosition = corner + new Vector3(0f, 1.25f, 0f);
                post.transform.localScale = new Vector3(0.7f, 2.5f, 0.7f);
                post.GetComponent<Renderer>().sharedMaterial = stone;
                var inward = (-new Vector3(corner.x, 0f, corner.z)).normalized;
                var at = corner + inward * 0.5f + new Vector3(0f, 1.6f, 0f);
                var holder = new GameObject("Torch");
                holder.transform.SetParent(transform, false);
                holder.transform.localPosition = at;
                holder.transform.localRotation = Quaternion.LookRotation(inward);
                holder.transform.localScale = Vector3.one * 0.9f;
                var torch = Phazeless.Looks.KayKit.Spawn(Phazeless.Looks.KayKit.Dungeon, "torch_mounted",
                    Phazeless.Looks.PolyHaven.For(Phazeless.Looks.PolyHaven.Use.Torch, Phazeless.Looks.KayKit.Atlas(Phazeless.Looks.KayKit.Dungeon, Phazeless.Looks.KayKit.DungeonTexture))
                    ?? Phazeless.Looks.KayKit.Material(Phazeless.Looks.KayKit.Dungeon, Phazeless.Looks.KayKit.DungeonTexture, Color.white, Phazeless.Looks.KayKit.Surface.Fire), holder.transform);
                Phazeless.Looks.DarkAtmosphere.NoShadows(torch);
                Phazeless.Looks.DarkAtmosphere.Torch(transform, at + inward * 0.4f + new Vector3(0f, 0.65f, 0f), 2.6f, 10f);
            }
        }

        void Box(string name, Vector3 at, Vector3 size, Material material)
        {
            var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.name = name;
            box.transform.SetParent(transform, false);
            box.transform.localPosition = at;
            box.transform.localScale = size;
            box.GetComponent<Renderer>().sharedMaterial = material;
        }

        DuelSide BuildFighter(DuelFighter kind, Loadout loadout, Faction faction, Vector3 at, float yaw, int seed, bool second)
        {
            var go = new GameObject($"{(second ? "Right" : "Left")} {kind}");
            go.transform.SetParent(transform, false);
            go.transform.SetPositionAndRotation(transform.position + at, Quaternion.Euler(0f, yaw, 0f));
            var side = new DuelSide { Kind = kind, Body = go };
            if (kind != DuelFighter.Autopilot)
            {
                // The second one darker, to tell them apart.
                var enemy = kind == DuelFighter.Ghoul ? EnemyKind.Ghoul : kind == DuelFighter.Warden ? EnemyKind.Warden : kind == DuelFighter.Brute ? EnemyKind.Brute : EnemyKind.Skeleton;
                side.Brain = SkeletonBuilder.Build(go, seed, look: second && kind == DuelFighter.Skeleton ? new Color(0.55f, 0.30f, 0.26f) : (Color?)null, loadout: loadout,
                    kind: enemy, wears: ArmourSettings.InUse ? Enemies.Of(enemy).Wears : default);
                // A difficulty given on the command line (-phazelessDifficulty) makes its enemies what the
                // last floor's row of it says (the boss's moves, the brute's): to watch them. Without one, as before.
                if (DifficultyTable.FromCommandLine(System.Environment.GetCommandLineArgs(), out _) is Difficulty d)
                    DifficultyTable.Apply(side.Brain, DifficultyTable.Row(d, 4));
                side.Health = go.GetComponent<Health>();
                side.Arm = go.GetComponent<SwordArmController>();
            }
            else
            {
                // As the bootstraps build a player, with the autopilot for the devices.
                go.SetActive(false);
                var body = go.AddComponent<ActiveRagdoll>();
                if (second) body.ClothesColor = new Color(0.55f, 0.18f, 0.16f);
                go.SetActive(true);
                go.AddComponent<ProceduralGait>();
                side.Health = go.AddComponent<Health>();
                side.Arm = go.AddComponent<SwordArmController>();
                side.Arm.Equip(loadout);
                go.AddComponent<CharacterIntentDriver>();
                go.AddComponent<DungeonAutopilot>().OpenField = true;
            }
            side.Health.Faction = faction;
            side.Health.RespawnDelay = 0f;
            side.Ragdoll = go.GetComponent<ActiveRagdoll>();
            side.Arm.EnsureInitialized();
            side.Loadout = side.Arm.Loadout; // in the FreeAim mode always the sword
            side.Arm.Sword.Hit += (hit, target, final) =>
            {
                side.Hits++;
                side.Damage += final;
            };
            side.LastYaw = side.Ragdoll.Pelvis.rotation.eulerAngles.y;
            return side;
        }

        void FixedUpdate()
        {
            if (IsOver || Left == null || Right == null) return;
            float dt = Time.fixedDeltaTime;
            Seconds += dt;
            int attacks = Left.Attacks + Right.Attacks;
            Watch(Left, dt);
            Watch(Right, dt);
            _lull = Left.Attacks + Right.Attacks > attacks ? 0f : _lull + dt;
            LongestLull = Mathf.Max(LongestLull, _lull);
            var between = Left.Ragdoll.Pelvis.position - Right.Ragdoll.Pelvis.position;
            between.y = 0f;
            ClosestDistance = Mathf.Min(ClosestDistance, between.magnitude);

            bool left = Left.Health.IsDead, right = Right.Health.IsDead;
            if (left && right) Outcome = DuelOutcome.DrawBothDead;
            else if (right) Outcome = DuelOutcome.LeftWins;
            else if (left) Outcome = DuelOutcome.RightWins;
            else if (Seconds >= TimeLimit) Outcome = DuelOutcome.DrawOnTime;
        }

        void Watch(DuelSide side, float dt)
        {
            var arm = side.Arm;
            bool attacking = arm.State == SwordArmState.Attack;
            if (arm.Mode == CombatMode.Committed)
            {
                if (arm.Swing.Count != side.LastSwing)
                {
                    side.LastSwing = arm.Swing.Count;
                    side.Attacks++;
                    side.Swings[(int)arm.Swing.Kind]++;
                }
                side.Parries = arm.Parries;
                side.Blocked = arm.BlowsAbsorbed;
            }
            else if (attacking && !side.WasAttacking) side.Attacks++;
            side.WasAttacking = attacking;

            var body = side.Ragdoll;
            bool limp = body.IsLimp;
            if (limp && !side.WasLimp && !side.Health.IsDead) side.Knockdowns++;
            side.WasLimp = limp;

            var pelvis = body.Pelvis.position - transform.position;
            side.LowestPelvis = Mathf.Min(side.LowestPelvis, pelvis.y);
            side.HighestPelvis = Mathf.Max(side.HighestPelvis, pelvis.y);
            side.FurthestOut = Mathf.Max(side.FurthestOut, Mathf.Max(Mathf.Abs(pelvis.x), Mathf.Abs(pelvis.z)));
            if (limp) return;
            float yaw = body.Pelvis.rotation.eulerAngles.y;
            side.Turned += Mathf.Abs(Mathf.DeltaAngle(side.LastYaw, yaw));
            side.LastYaw = yaw;
            if (body.Strength > 0.95f && Vector3.Angle(body.Part(BodyPartId.Chest).Body.rotation * Vector3.up, Vector3.up) > 45f) side.LeaningSeconds += dt;
        }

        /// <summary>One line about a side: "Skeleton hp 20/55, 7 attacks (F3 B2 T1 H1), 4 hits for 80, ..."</summary>
        static string Describe(DuelSide s)
        {
            string swings = s.Arm.Mode == CombatMode.Committed
                ? $" (forehand {s.Swings[(int)SwingKind.Forehand]}, backhand {s.Swings[(int)SwingKind.Backhand]}, thrust {s.Swings[(int)SwingKind.Thrust]}, heavy {s.Swings[(int)SwingKind.Heavy]})"
                : "";
            return $"{s.Kind}{Holding(s)} health {F(s.Health.Wounds, "F0")}{(s.Health.HasTwoPools ? "/" + F(s.Health.Daze, "F0") : "")} of {F(s.Health.MaxHealth, "F0")}, " +
                   $"attacks {s.Attacks}{swings}, hits {s.Hits} for {F(s.Damage, "F0")}, parries {s.Parries}, blocked {s.Blocked}, knocked down {s.Knockdowns}";
        }

        static string Holding(DuelSide s) => (s.Loadout == Loadout.Sword ? "" : $" ({s.Loadout.Name()})") + (Armour.WornBy(s.Arm).Nothing ? "" : $" in {Armour.WornBy(s.Arm)}");

        public string Summary() =>
            $"{Left.Kind}{Holding(Left)} vs {Right.Kind}{Holding(Right)} seed {Seed}: {Outcome} after {F(Seconds)} s; left {Describe(Left)}; right {Describe(Right)}; longest lull {F(LongestLull)} s";
    }
}
