using System.Collections.Generic;
using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// The numbers of a run's cards that change a fight (PlayerMoves.Perks). Each is a default chosen
    /// by Claude, kept here by name and listed in STATUS.md.
    /// </summary>
    public static class PerkTuning
    {
        /// <summary>A critical blow: times the damage.</summary>
        public const float CritFactor = 2f;
        /// <summary>The block's answer: seconds after the guard stopped a blow in which the next blow of one's own is a sure critical one.</summary>
        public const float RiposteSeconds = 1.5f;
        /// <summary>The smite: times the damage of the first blow on an enemy that is still whole.</summary>
        public const float SmiteFactor = 1.75f;
        /// <summary>Lightning: its own damage (goes through armour), the share of poise it takes, metres it falls from.</summary>
        public const float LightningDamage = 12f, LightningPoise = 0.35f, LightningHeight = 7f;
        /// <summary>Cleave: the share of a killing blow's damage the nearest other enemy takes, and within how many metres of the dead one.</summary>
        public const float CleaveShare = 0.5f, CleaveReach = 2.5f;
        /// <summary>Second wind: below this share of health, once per floor, this share of health back and the poise whole.</summary>
        public const float SecondWindBelow = 0.25f, SecondWindHeals = 0.35f;
        /// <summary>Fury: below this share of health.</summary>
        public const float FuryBelow = 0.35f;
        /// <summary>Metres round the struck one that a heavy blow's sweep reaches.</summary>
        public const float SweepRadius = 2f;
    }

    /// <summary>
    /// What a run's cards add to a player's fight (written by PlayerUpgrades on a player's body; all
    /// 0 / false without them: the rules as written). None of them touches the kick.
    /// </summary>
    public struct MovePerks
    {
        /// <summary>Chance (0..1) that a blow of one's own is a critical one.</summary>
        public float CritChance;
        /// <summary>After the guard stopped a blow, the next blow within <see cref="PerkTuning.RiposteSeconds"/> is a sure critical one.</summary>
        public bool Riposte;
        /// <summary>A finished cut is answered at once by the cut from the other side (CommittedSwing.FollowUp).</summary>
        public bool FollowUp;
        /// <summary>Chance (0..1) that a blow calls lightning down on the one struck.</summary>
        public float LightningChance;
        /// <summary>The first blow on an enemy that is still whole does <see cref="PerkTuning.SmiteFactor"/> times the damage.</summary>
        public bool Smite;
        /// <summary>A killing blow goes on into the nearest other enemy.</summary>
        public bool Cleave;
        /// <summary>Once per floor, low on health: health and poise back.</summary>
        public bool SecondWind;
        /// <summary>A heavy blow's share of damage for every other enemy within 2 m of the one struck; 0 none.</summary>
        public float Sweep;
        /// <summary>Below 35 % health: this much faster and harder; 0 none.</summary>
        public float Fury;
    }

    /// <summary>What a card did, to be heard and seen (FeedbackHub, the HUD's numbers): kinds go over the wire.</summary>
    public enum PerkCueKind : byte
    {
        None = 0,
        Crit = 1,
        Smite = 2,
        Lightning = 3,
        FollowUp = 4,
        /// <summary>The guard stopped a blow: the next one will be a critical one.</summary>
        RiposteReady = 5,
        Cleave = 6,
        /// <summary>Health back for a kill (Value: how much).</summary>
        Heal = 7,
        /// <summary>Second wind (Value: how much health came back).</summary>
        SecondWind = 8,
        Sweep = 9,
        // The paths (protocol 16).
        /// <summary>A stance taken (Value: the Stance).</summary>
        StanceChanged = 10,
        /// <summary>The storm stance's charge grew (Value: charges now).</summary>
        Charge = 11,
        /// <summary>Flourish: a crit hastened the next swing.</summary>
        Flourish = 12,
        /// <summary>Tempest: the bolt's wave round the one struck (Value: how many it reached).</summary>
        Tempest = 13,
        /// <summary>The executioner's killing blow steadied the one who struck.</summary>
        Execution = 14,
    }

    public struct PerkCue
    {
        public PerkCueKind Kind;
        public Vector3 Point;
        /// <summary>A number that goes with it (health back), 0 if none.</summary>
        public float Value;
        /// <summary>Whose card it is, and on whom it fell (may be null).</summary>
        public Health By, On;
    }

    /// <summary>
    /// Where a card's effect is told: on the peer that decides it (the host, offline), and on a co-op
    /// client when the host's word arrives (NetCharacter relays it). Static, like <see cref="MoveCues"/>.
    /// </summary>
    public static class PerkCues
    {
        public static event System.Action<PerkCue> Happened;
        /// <summary>The largest kind (a client checks what it is told against it). Below 16: <see cref="Told"/>.</summary>
        public const PerkCueKind LastKind = PerkCueKind.Execution;
        /// <summary>Cues told so far, of each kind (tests).</summary>
        public static readonly int[] Told = new int[16];
        public static void Tell(in PerkCue cue)
        {
            if ((int)cue.Kind < Told.Length) Told[(int)cue.Kind]++;
            Happened?.Invoke(cue);
        }
    }

    // What a run's cards do while fighting. Decided on the peer that simulates (the host, offline);
    // a co-op client is told (PerkCues over NetCharacter). Written by PlayerUpgrades; nothing here
    // without them.
    public sealed partial class PlayerMoves
    {
        /// <summary>Upgrades of a run (PlayerUpgrades): what a fight gets beyond the rules.</summary>
        [System.NonSerialized] public MovePerks Perks;

        /// <summary>
        /// The dice of the cards: a number in [0, 1) per roll, a card fires below its chance. Tests set
        /// it (0: everything fires; 1: nothing does); null is Random.value.
        /// </summary>
        public static System.Func<float> Roll;
        static float Dice() => Roll != null ? Roll() : Random.value;

        int _guardSeen = -1, _sweptSwing = -1, _followUpsSeen;
        float _riposteUntil = float.NegativeInfinity;
        bool _secondWindUsed;
        Sword _hookedSword;
        Health _hookedHealth;
        CharacterIntentDriver _driver;
        readonly HashSet<Health> _struckBefore = new HashSet<Health>();
        static readonly Collider[] s_near = new Collider[64];

        /// <summary>The block's answer is ready (the next blow is a sure critical one).</summary>
        public bool RiposteReady => Perks.Riposte && Time.time < _riposteUntil;
        /// <summary>Fury holds (low on health, with the card).</summary>
        public bool Furious { get; private set; }
        /// <summary>What the cards did so far (tests and the log).</summary>
        public int Ripostes { get; private set; }
        public int Crits { get; private set; }
        public int Smites { get; private set; }
        public int Bolts { get; private set; }
        public int Cleaves { get; private set; }
        public int Sweeps { get; private set; }
        public int SecondWinds { get; private set; }
        /// <summary>Second wind has been used on this body (it comes back with the next floor's body).</summary>
        public bool SecondWindUsed => _secondWindUsed;

        void LateUpdate()
        {
            HookHealth();
            var arm = Arm;
            if (arm == null || _health == null) return;
            Hook(arm.Sword);
            HookClashes(arm.Sword);
            KeepStanceHonest();
            if (arm.Swing != null)
            {
                arm.Swing.FollowUp = Perks.FollowUp;
                if (arm.Swing.FollowUps != _followUpsSeen)
                {
                    _followUpsSeen = arm.Swing.FollowUps;
                    var tip = arm.Sword != null ? arm.Sword.TipPosition : _ragdoll.Pelvis.position;
                    PerkCues.Tell(new PerkCue { Kind = PerkCueKind.FollowUp, Point = tip, By = _health });
                    Log("follow-up", null, 0f);
                }
            }
            // The guard stopped a blow (on the weapon or the shield): the answer is ready.
            int guard = arm.BlowsAbsorbed;
            if (_guardSeen >= 0 && guard > _guardSeen) PathsOnGuard();
            if (Perks.Riposte && _guardSeen >= 0 && guard > _guardSeen)
            {
                _riposteUntil = Time.time + PerkTuning.RiposteSeconds;
                var at = arm.Sword != null ? arm.Sword.TipPosition : _ragdoll.Pelvis.position;
                PerkCues.Tell(new PerkCue { Kind = PerkCueKind.RiposteReady, Point = at, By = _health });
            }
            _guardSeen = guard;

            Furious = Perks.Fury > 0f && !_health.IsDead && _health.MaxHealth > 0f && _health.Current / _health.MaxHealth < PerkTuning.FuryBelow;
            arm.MomentBonus = Furious ? 1f + Perks.Fury : 1f;
            if (_driver == null) _driver = GetComponent<CharacterIntentDriver>();
            if (_driver != null) _driver.SpeedFactor = Furious ? 1f + Perks.Fury : 1f;
        }

        void Hook(Sword sword)
        {
            if (sword == _hookedSword) return;
            Unhook();
            _hookedSword = sword;
            if (sword != null)
            {
                sword.Hit += OnOwnHit;
                sword.Shape = ShapeOwnBlow;
            }
        }

        void Unhook()
        {
            if (_hookedSword == null) return;
            _hookedSword.Hit -= OnOwnHit;
            if (_hookedSword.Shape == (Sword.BlowShaper)ShapeOwnBlow) _hookedSword.Shape = null;
            _hookedSword = null;
        }

        void HookHealth()
        {
            if (_hookedHealth == _health) return;
            if (_hookedHealth != null) _hookedHealth.Damaged -= OnOwnDamaged;
            _hookedHealth = _health;
            if (_health != null) _health.Damaged += OnOwnDamaged;
        }

        void OnDisable()
        {
            Unhook();
            UnhookClashes();
            if (_hookedHealth != null) _hookedHealth.Damaged -= OnOwnDamaged;
            _hookedHealth = null;
        }

        /// <summary>Just before a blow of one's own lands: the smite, the critical blow (Sword.Shape).</summary>
        void ShapeOwnBlow(Health target, ref HitInfo hit)
        {
            if (target == null || _health == null || !MayHurt(_health, target)) return;
            float factor = 1f;
            bool fresh = _struckBefore.Add(target);
            if (_struckBefore.Count > 256) _struckBefore.Clear();
            if (Perks.Smite && fresh && target.Current >= target.MaxHealth - 0.01f)
            {
                factor *= PerkTuning.SmiteFactor;
                hit.Mark |= HitMark.Smite;
                Smites++;
                PerkCues.Tell(new PerkCue { Kind = PerkCueKind.Smite, Point = hit.Point, By = _health, On = target });
                Log("smite", target, 0f);
            }
            bool crit = false;
            if (PathCrit()) crit = true;
            else if (RiposteReady)
            {
                crit = true;
                Ripostes++;
                _riposteUntil = float.NegativeInfinity; // this blow had it
            }
            else if (Perks.CritChance > 0f && Dice() < Perks.CritChance) crit = true;
            if (crit)
            {
                factor *= PerkTuning.CritFactor;
                hit.Mark |= HitMark.Crit;
                Crits++;
                PerkCues.Tell(new PerkCue { Kind = PerkCueKind.Crit, Point = hit.Point, By = _health, On = target });
                Log("crit", target, 0f);
            }
            if (factor == 1f) return;
            hit.Damage *= factor;
            hit.Blunt *= factor;
            hit.Cutting *= factor;
            hit.Piercing *= factor;
        }

        /// <summary>After a blow of one's own landed (Sword.Hit, after the physics step): the sweep, lightning, the cleave.</summary>
        void OnOwnHit(HitInfo hit, Health target, float final)
        {
            var arm = Arm;
            if (Perks.Sweep > 0f && arm != null && arm.Swing != null && arm.Swing.Kind == SwingKind.Heavy && _sweptSwing != arm.Swing.Count)
            {
                _sweptSwing = arm.Swing.Count;
                Sweep(hit, target);
            }
            if (target == null) return;
            PathsOnOwnHit(in hit, target);
            if (Perks.Cleave && target.IsDead) Cleave(hit, target, final);
            if (Perks.LightningChance > 0f && !target.IsDead && MayHurt(_health, target) && Dice() < Perks.LightningChance) Bolt(target);
        }

        void Sweep(HitInfo hit, Health struck)
        {
            int n = Physics.OverlapSphereNonAlloc(hit.Point, PerkTuning.SweepRadius, s_near, ~0, QueryTriggerInteraction.Ignore);
            var done = new HashSet<Health>();
            for (int i = 0; i < n; i++)
            {
                if (!Health.TryFind(s_near[i], out var h, out _) || h == struck || h == _health || !done.Add(h) || !MayHurt(_health, h)) continue;
                var swept = hit;
                swept.Part = BodyPartId.Chest;
                swept.Point = h.Ragdoll.Part(BodyPartId.Chest).Body.position;
                swept.Damage *= Perks.Sweep;
                swept.Blunt *= Perks.Sweep;
                swept.Cutting *= Perks.Sweep;
                swept.Piercing *= Perks.Sweep;
                swept.Velocity = Vector3.zero;
                swept.Attacker = gameObject;
                swept.Mark = HitMark.None;
                h.ApplyHit(swept);
                Sweeps++;
            }
            if (done.Count > 0) PerkCues.Tell(new PerkCue { Kind = PerkCueKind.Sweep, Point = hit.Point, By = _health, On = struck });
        }

        /// <summary>A killing blow goes on: the nearest other enemy within reach of the dead one takes a share of it.</summary>
        void Cleave(HitInfo hit, Health dead, float final)
        {
            var from = dead.Ragdoll != null ? dead.Ragdoll.Pelvis.position : hit.Point;
            Health next = null;
            float best = PerkTuning.CleaveReach;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (h == null || h == dead || h == _health || h.IsDead || h.IsReplica || h.Ragdoll == null || !MayHurt(_health, h)) continue;
                if (h.gameObject.scene != gameObject.scene) continue;
                var d = h.Ragdoll.Pelvis.position - from;
                d.y = 0f;
                if (d.magnitude > best) continue;
                best = d.magnitude;
                next = h;
            }
            if (next == null) return;
            float share = Mathf.Max(hit.Damage, final) * PerkTuning.CleaveShare;
            var at = next.Ragdoll.Part(BodyPartId.Chest).Body.position;
            var cleft = new HitInfo
            {
                Part = BodyPartId.Chest, Point = at, Damage = share,
                Cutting = hit.Type == DamageType.None ? 0f : share, // a cut, if the blow said what it was
                Attacker = gameObject, Source = HitSource.Cleave, Mark = HitMark.Cleave,
            };
            float dealt = next.ApplyHit(cleft);
            Cleaves++;
            PerkCues.Tell(new PerkCue { Kind = PerkCueKind.Cleave, Point = at, Value = dealt, By = _health, On = next });
            Log("cleave", next, dealt);
        }

        /// <summary>Lightning on the one struck: its own damage, a stagger, its wind-up cut short.</summary>
        void Bolt(Health target)
        {
            var at = target.Ragdoll.Part(BodyPartId.Chest).Body.position;
            float dealt = target.ApplyHit(new HitInfo
            {
                Part = BodyPartId.Chest, Point = at, Damage = PerkTuning.LightningDamage,
                Attacker = gameObject, Source = HitSource.Lightning, Mark = HitMark.Lightning,
            });
            if (!target.IsDead)
            {
                target.TakePoise(PerkTuning.LightningPoise);
                var arm = target.GetComponent<SwordArmController>();
                if (arm != null && arm.Swing != null && arm.Swing.WindingUp) arm.Swing.Break();
            }
            Bolts++;
            PerkCues.Tell(new PerkCue { Kind = PerkCueKind.Lightning, Point = at, Value = dealt, By = _health, On = target });
            Log("lightning", target, dealt);
        }

        /// <summary>A blow on this body: second wind, if it is low enough and has not been used on this floor.</summary>
        void OnOwnDamaged(HitInfo hit, float final)
        {
            if (!Perks.SecondWind || _secondWindUsed || _health == null || _health.IsDead || _health.IsReplica) return;
            if (_health.MaxHealth <= 0f || _health.Current <= 0f || _health.Current / _health.MaxHealth >= PerkTuning.SecondWindBelow) return;
            _secondWindUsed = true;
            // After the blow is done with (this is inside Health.ApplyHit), not in the middle of it.
            _later.Add(() =>
            {
                if (_health == null || _health.IsDead) return;
                float got = _health.Heal(_health.MaxHealth * PerkTuning.SecondWindHeals);
                _health.Steady();
                SecondWinds++;
                PerkCues.Tell(new PerkCue { Kind = PerkCueKind.SecondWind, Point = _ragdoll.Part(BodyPartId.Chest).Body.position, Value = got, By = _health });
                Log("second-wind", null, got);
            });
        }

        void Log(string what, Health on, float amount) =>
            DungeonLog?.Invoke($"card {what} by={name.Replace(' ', '_')}" + (on != null ? $" on={on.name.Replace(' ', '_')}" : "") + (amount > 0f ? $" amount={amount:F1}" : ""));
    }
}
