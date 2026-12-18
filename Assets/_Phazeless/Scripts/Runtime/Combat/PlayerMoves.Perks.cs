using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    // What a run's cards (MovePerks) do while fighting: the riposte's moment, fury, the heavy blow's
    // sweep, the killing blow that throws the body. Written by PlayerUpgrades; nothing here without them.
    public sealed partial class PlayerMoves
    {
        /// <summary>Seconds after a blow was stopped by this body's guard in which a riposte counts.</summary>
        public const float RiposteSeconds = 1f;
        /// <summary>Fury: below this share of health.</summary>
        public const float FuryBelow = 0.35f;
        /// <summary>Metres round the struck one that a sweep reaches.</summary>
        public const float SweepRadius = 2f;

        int _guardSeen = -1, _sweptSwing = -1;
        float _riposteUntil = float.NegativeInfinity;
        Sword _hookedSword;
        CharacterIntentDriver _driver;
        static readonly Collider[] s_sweep = new Collider[64];

        /// <summary>A riposte is ready (the next blow is the stronger one).</summary>
        public bool RiposteReady => Time.time < _riposteUntil;
        /// <summary>Fury holds (low on health, with the card).</summary>
        public bool Furious { get; private set; }
        /// <summary>Ripostes, sweeps and bodies thrown by a killing blow (for tests and the log).</summary>
        public int Ripostes { get; private set; }
        public int Sweeps { get; private set; }
        public int BodiesThrown { get; private set; }

        void LateUpdate()
        {
            var arm = Arm;
            if (arm == null || _health == null) return;
            Hook(arm.Sword);
            int guard = arm.Parries + arm.BlowsAbsorbed;
            if (Perks.Riposte > 0f && _guardSeen >= 0 && guard > _guardSeen) _riposteUntil = Time.time + RiposteSeconds;
            _guardSeen = guard;

            float moment = 1f;
            if (Perks.Riposte > 0f && RiposteReady) moment *= 1f + Perks.Riposte;
            Furious = Perks.Fury > 0f && !_health.IsDead && _health.MaxHealth > 0f && _health.Current / _health.MaxHealth < FuryBelow;
            if (Furious) moment *= 1f + Perks.Fury;
            arm.MomentBonus = moment;
            if (_driver == null) _driver = GetComponent<CharacterIntentDriver>();
            if (_driver != null) _driver.SpeedFactor = Furious ? 1f + Perks.Fury : 1f;
        }

        void Hook(Sword sword)
        {
            if (sword == _hookedSword) return;
            if (_hookedSword != null) _hookedSword.Hit -= OnOwnHit;
            _hookedSword = sword;
            if (sword != null) sword.Hit += OnOwnHit;
        }

        void OnDisable()
        {
            if (_hookedSword != null) _hookedSword.Hit -= OnOwnHit;
            _hookedSword = null;
        }

        void OnOwnHit(HitInfo hit, Health target, float final)
        {
            if (RiposteReady)
            {
                Ripostes++;
                _riposteUntil = float.NegativeInfinity; // the next blow had it
                // At once, not at the end of the frame: another contact in this frame's later physics steps must not have it too.
                if (Arm != null) Arm.MomentBonus = Furious ? 1f + Perks.Fury : 1f;
                DungeonLog?.Invoke($"riposte by={name.Replace(' ', '_')} damage={final:F1}");
            }
            var arm = Arm;
            if (Perks.Sweep > 0f && arm != null && arm.Swing != null && arm.Swing.Kind == SwingKind.Heavy && _sweptSwing != arm.Swing.Count)
            {
                _sweptSwing = arm.Swing.Count;
                Sweep(hit, target);
            }
            if (Perks.KillThrow > 0f && target != null && target.IsDead && target.Ragdoll != null)
            {
                var away = target.Ragdoll.Pelvis.position - _ragdoll.Pelvis.position;
                away.y = 0f;
                if (away.sqrMagnitude < 1e-4f) away = Forward;
                Throw(target, away.normalized * Perks.KillThrow, 0.3f, _health);
                BodiesThrown++;
                DungeonLog?.Invoke($"last push by={name.Replace(' ', '_')} body={target.name.Replace(' ', '_')}");
            }
        }

        void Sweep(HitInfo hit, Health struck)
        {
            int n = Physics.OverlapSphereNonAlloc(hit.Point, SweepRadius, s_sweep, ~0, QueryTriggerInteraction.Ignore);
            var done = new System.Collections.Generic.HashSet<Health>();
            for (int i = 0; i < n; i++)
            {
                if (!Health.TryFind(s_sweep[i], out var h, out var part) || h == struck || h == _health || !done.Add(h) || !MayHurt(_health, h)) continue;
                var swept = hit;
                swept.Part = BodyPartId.Chest;
                swept.Point = h.Ragdoll.Part(BodyPartId.Chest).Body.position;
                swept.Damage *= Perks.Sweep;
                swept.Blunt *= Perks.Sweep;
                swept.Cutting *= Perks.Sweep;
                swept.Piercing *= Perks.Sweep;
                swept.Velocity = Vector3.zero;
                swept.Attacker = gameObject;
                h.ApplyHit(swept);
                Sweeps++;
            }
            if (done.Count > 0) MoveCues.Tell(new MoveCue { Kind = MoveCueKind.Burst, Point = hit.Point, Strength = 0.6f, By = _health, On = struck });
        }
    }
}
