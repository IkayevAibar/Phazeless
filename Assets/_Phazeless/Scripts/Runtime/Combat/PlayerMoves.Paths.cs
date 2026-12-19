using System.Collections.Generic;
using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>The numbers of the paths' later steps (PlayerMoves.Paths). Defaults chosen by Claude, listed in docs/PROGRESSION.md.</summary>
    public static class PathTuning
    {
        /// <summary>Flourish (the duelist's top): after a critical blow the next swing begins at once and this much faster.</summary>
        public const float FlourishSpeed = 1.3f;
        /// <summary>Chain lightning: metres a bolt jumps to the next enemy, and the share of its damage there.</summary>
        public const float ChainReach = 3f, ChainShare = 0.6f;
        /// <summary>Tempest (the storm's top): a bolt fells the one struck, and a wave this wide hurts and shakes those round it.</summary>
        public const float TempestRadius = 2f, TempestShare = 0.5f, TempestPoise = 0.3f;
        /// <summary>Thunderclap (brute + storm): seconds between two bolts it calls.</summary>
        public const float ThunderclapEvery = 1.5f;
    }

    /// <summary>What the paths' cards give (PlayerUpgrades writes it; all 0 / false without them).</summary>
    public struct PathPerks
    {
        /// <summary>The stances this body may take (a bit per Stance: 1 &lt;&lt; (int)stance); Normal is always there.</summary>
        public int Stances;
        /// <summary>The duelist's top: a crit hastens the next swing.</summary>
        public bool Flourish;
        /// <summary>The brute's top: a killing blow steadies the one who struck (the cleave is its card's).</summary>
        public bool Executioner;
        /// <summary>The storm: a bolt jumps on; the guard stopping a blow is a charge; the storm's top.</summary>
        public bool Chain, ThunderGuard, Tempest;
        /// <summary>Duelist + storm: a crit is a charge in any stance.</summary>
        public bool Spark;
        /// <summary>Brute + storm: a heavy blow that breaks a guard calls a bolt on the one behind it.</summary>
        public bool Thunderclap;
        /// <summary>Duelist + brute: a change of stance takes no time, and the first blow after it is a sure crit.</summary>
        public bool BladeMaster;

        public bool Has(Stance s) => s == Stance.Normal || (Stances & (1 << (int)s)) != 0;
        public static int Bit(Stance s) => 1 << (int)s;
    }

    // The paths: the stance a body fights in, the storm's charges, and what the later steps of each
    // path do. Decided on the peer that simulates; a co-op client sees the stance in the character's
    // info (NetCharacter) and the effects as PerkCues.
    public sealed partial class PlayerMoves
    {
        [System.NonSerialized] public PathPerks Paths;
        /// <summary>Told when a stance is taken (PlayerUpgrades keeps it for the next floor's body).</summary>
        [System.NonSerialized] public System.Action<Stance> StanceTaken;

        /// <summary>The storm's charges now (0..StormCharges; at StormCharges the next blow that lands calls the bolt).</summary>
        public int Charges { get; private set; }
        public int StanceChanges { get; private set; }
        public int Flourishes { get; private set; }
        public int Executions { get; private set; }
        public int Chains { get; private set; }
        public int Tempests { get; private set; }
        public int Thunderclaps { get; private set; }
        public int StormBolts { get; private set; }
        bool _switchCrit;
        float _lastThunderclap = float.NegativeInfinity;
        Sword _clashHooked;

        /// <summary>The stance now (the arm's: it is the one that swings by it).</summary>
        public Stance Stance => Arm != null ? Arm.Stance : Stance.Normal;

        /// <summary>The next stance this body has after the one it is in (Tab): in order, round to Normal.</summary>
        public Stance NextStance()
        {
            var now = Stance;
            for (int i = 1; i <= StanceTuning.Count; i++)
            {
                var s = (Stance)(((int)now + i) % StanceTuning.Count);
                if (Paths.Has(s)) return s;
            }
            return now;
        }

        /// <summary>
        /// Take this stance (if this body has it). A change in a fight holds blows back a moment (not
        /// with Blade master), and the swing under way is let go. <paramref name="quiet"/>: no cue and
        /// no hold (a new floor's body taking up the stance it had).
        /// </summary>
        public bool TakeStance(Stance s, bool quiet = false)
        {
            var arm = Arm;
            if (arm == null || !Paths.Has(s) || arm.Stance == s) return false;
            arm.Stance = s;
            if (s != Stance.Storm && !Paths.Spark) Charges = 0;
            StanceTaken?.Invoke(s);
            if (quiet) return true;
            StanceChanges++;
            if (Paths.BladeMaster) _switchCrit = true;
            else if (arm.Swing != null) { arm.Swing.Break(); arm.Swing.Hold(StanceTuning.SwitchSeconds); }
            var at = arm.Sword != null ? arm.Sword.TipPosition : _ragdoll.Pelvis.position;
            PerkCues.Tell(new PerkCue { Kind = PerkCueKind.StanceChanged, Point = at, Value = (int)s, By = _health });
            Log("stance-" + s.ToString().ToLowerInvariant(), null, 0f);
            return true;
        }

        /// <summary>A body that lost a stance it was in (its cards laid anew) goes back to Normal.</summary>
        void KeepStanceHonest()
        {
            var arm = Arm;
            if (arm != null && !Paths.Has(arm.Stance)) arm.Stance = Stance.Normal;
        }

        /// <summary>Blade master's sure crit after a change of stance (ShapeOwnBlow asks; once).</summary>
        bool PathCrit()
        {
            if (!_switchCrit) return false;
            _switchCrit = false;
            return true;
        }

        /// <summary>A crit of one's own landed: Flourish hastens the next swing; Spark makes it a charge.</summary>
        void OnOwnCrit(Health target)
        {
            var arm = Arm;
            if (Paths.Flourish && arm != null && arm.Swing != null)
            {
                arm.Swing.Hasten(PathTuning.FlourishSpeed);
                Flourishes++;
                PerkCues.Tell(new PerkCue { Kind = PerkCueKind.Flourish, Point = arm.Sword != null ? arm.Sword.TipPosition : _ragdoll.Pelvis.position, By = _health, On = target });
                Log("flourish", target, 0f);
            }
            if (Paths.Spark && Stance != Stance.Storm) Charge(target);
        }

        /// <summary>A blow of one's own landed (after the cards): the storm's charge, the executioner.</summary>
        void PathsOnOwnHit(in HitInfo hit, Health target)
        {
            if (target == null) return;
            // The killing blow first: MayHurt says no to the dead, and this one is for the dead (an enemy, not a friend).
            if (Paths.Executioner && target.IsDead && target != _health && (_health == null || target.Faction != _health.Faction)) Execute(hit, target);
            if (!MayHurt(_health, target)) return;
            if ((hit.Mark & HitMark.Crit) != 0) OnOwnCrit(target);
            if (Stance == Stance.Storm) Charge(target);
        }

        /// <summary>One more charge; a full charge comes down as a bolt on <paramref name="on"/> (or waits for the next blow that lands).</summary>
        void Charge(Health on)
        {
            Charges = Mathf.Min(Charges + 1, StanceTuning.StormCharges);
            if (Charges >= StanceTuning.StormCharges && on != null && !on.IsDead)
            {
                Charges = 0;
                StormBolts++;
                StormBolt(on);
                return;
            }
            var at = Arm != null && Arm.Sword != null ? Arm.Sword.TipPosition : _ragdoll.Pelvis.position;
            PerkCues.Tell(new PerkCue { Kind = PerkCueKind.Charge, Point = at, Value = Charges, By = _health });
        }

        /// <summary>The storm's bolt (the stance's, Thunderclap's): Bolt, and what the storm's later steps add.</summary>
        void StormBolt(Health on)
        {
            Bolt(on);
            if (Paths.Tempest) Tempest(on);
            if (Paths.Chain) ChainFrom(on);
        }

        bool Fair(Health h, Health but) =>
            h != null && h != but && h != _health && !h.IsDead && !h.IsReplica && h.Ragdoll != null && MayHurt(_health, h) && h.gameObject.scene == gameObject.scene;

        void ChainFrom(Health first)
        {
            if (first.Ragdoll == null) return;
            var from = first.Ragdoll.Pelvis.position;
            Health next = null;
            float best = PathTuning.ChainReach;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (!Fair(h, first)) continue;
                var d = h.Ragdoll.Pelvis.position - from;
                d.y = 0f;
                if (d.magnitude > best) continue;
                best = d.magnitude;
                next = h;
            }
            if (next == null) return;
            var at = next.Ragdoll.Part(BodyPartId.Chest).Body.position;
            float dealt = next.ApplyHit(new HitInfo
            {
                Part = BodyPartId.Chest, Point = at, Damage = PerkTuning.LightningDamage * PathTuning.ChainShare,
                Attacker = gameObject, Source = HitSource.Lightning, Mark = HitMark.Lightning,
            });
            if (!next.IsDead) next.TakePoise(PerkTuning.LightningPoise);
            Chains++;
            PerkCues.Tell(new PerkCue { Kind = PerkCueKind.Lightning, Point = at, Value = dealt, By = _health, On = next });
            Log("chain-lightning", next, dealt);
        }

        void Tempest(Health center)
        {
            if (center.Ragdoll == null) return;
            if (!center.IsDead) center.TakePoise(1f); // felled
            var at = center.Ragdoll.Pelvis.position;
            var all = CharacterRegistry.All;
            var reached = new List<Health>();
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (!Fair(h, center) || reached.Contains(h)) continue;
                var d = h.Ragdoll.Pelvis.position - at;
                d.y = 0f;
                if (d.magnitude > PathTuning.TempestRadius) continue;
                reached.Add(h);
            }
            foreach (var h in reached)
            {
                h.ApplyHit(new HitInfo
                {
                    Part = BodyPartId.Chest, Point = h.Ragdoll.Pelvis.position, Damage = PerkTuning.LightningDamage * PathTuning.TempestShare,
                    Attacker = gameObject, Source = HitSource.Lightning, Mark = HitMark.Lightning,
                });
                if (!h.IsDead) h.TakePoise(PathTuning.TempestPoise);
            }
            Tempests++;
            PerkCues.Tell(new PerkCue { Kind = PerkCueKind.Tempest, Point = at, Value = reached.Count, By = _health, On = center });
            Log("tempest", center, reached.Count);
        }

        /// <summary>The brute's top: a killing blow steadies the one who struck (its card cleaves on as well).</summary>
        void Execute(in HitInfo hit, Health dead)
        {
            _health.Steady();
            Executions++;
            var at = dead.Ragdoll != null ? dead.Ragdoll.Pelvis.position : hit.Point;
            PerkCues.Tell(new PerkCue { Kind = PerkCueKind.Execution, Point = at, By = _health, On = dead });
            Log("execution", dead, 0f);
        }

        /// <summary>Our own sword met a weapon or a shield (Thunderclap).</summary>
        void HookClashes(Sword sword)
        {
            if (sword == _clashHooked) return;
            if (_clashHooked != null) _clashHooked.Clashed -= OnOwnClash;
            _clashHooked = sword;
            if (sword != null) sword.Clashed += OnOwnClash;
        }

        void UnhookClashes()
        {
            if (_clashHooked != null) _clashHooked.Clashed -= OnOwnClash;
            _clashHooked = null;
        }

        void OnOwnClash(ClashInfo clash)
        {
            if (!Paths.Thunderclap || !clash.BrokeGuard || Arm == null || Arm.Swing == null || Arm.Swing.Kind != SwingKind.Heavy) return;
            var holder = clash.Against;
            if (holder == null || !Fair(holder, null)) return;
            if (Time.time - _lastThunderclap < PathTuning.ThunderclapEvery) return;
            _lastThunderclap = Time.time;
            Thunderclaps++;
            Log("thunderclap", holder, 0f);
            _later.Add(() => { if (holder != null && !holder.IsDead) StormBolt(holder); }); // (not inside the physics step's contact)
        }

        /// <summary>The guard stopped a blow (LateUpdate sees it): Thunder guard makes it a charge.</summary>
        void PathsOnGuard()
        {
            if (Paths.ThunderGuard && (Stance == Stance.Storm || Paths.Spark)) Charge(null);
        }
    }
}
