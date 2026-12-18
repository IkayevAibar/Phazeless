using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.AI
{
    /// <summary>What makes an elite what it is: one trait each. The number goes over the wire (NetCharacterInfo.Elite, protocol 14).</summary>
    public enum EliteTrait : byte
    {
        None = 0,
        /// <summary>«быстрый»: swings and walks quicker.</summary>
        Quick = 1,
        /// <summary>«стойкий»: a steady guard: parries early and well, is hard to put off balance, its guard wears slowly.</summary>
        Guarded = 2,
        /// <summary>«яростный»: at half its health it flies into a rage: quicker, and presses without rest.</summary>
        Enraged = 3,
        /// <summary>«вожак»: every few seconds it rallies those near it: they press at once.</summary>
        Rallying = 4,
    }

    /// <summary>The name over an enemy's health bar (an elite, the brute). Only to be seen; every peer has its own.</summary>
    public sealed class EnemyNameplate : MonoBehaviour
    {
        public string Text;
        public Color Color = new Color(1f, 0.82f, 0.35f);
    }

    /// <summary>
    /// The rare stronger enemy: an ordinary one (a skeleton, a ghoul) with one trait, a golden tint,
    /// a red crest and its name over its bar. From the second floor on, at most one in a room, as
    /// often as the difficulty's row says (<see cref="DifficultyRow.ElitePercent"/>; never at
    /// «Спокойно»). Its numbers, chosen by Claude, are here.
    /// </summary>
    public static class Elites
    {
        /// <summary>Times its health, whatever its trait.</summary>
        public const float Health = 1.4f;
        /// <summary>«быстрый»: times its swing speed and its pace. (The wind-up test holds this to the shortest wind-up.)</summary>
        public const float QuickSwing = 1.2f, QuickPace = 1.2f;
        /// <summary>«стойкий»: skill added, times what a blow takes of its poise, times how fast its guard wears.</summary>
        public const float GuardedSkill = 0.3f, GuardedPoise = 0.5f, GuardedWear = 0.5f;
        /// <summary>«яростный»: at what share of its health, and times its swing speed then.</summary>
        public const float RageAt = 0.5f, RageSwing = 1.2f;
        /// <summary>«вожак»: seconds between two rallies, and how far it is heard.</summary>
        public const float RallyEvery = 5f, RallyReach = 6f;

        static readonly Color Gold = new Color(0.95f, 0.75f, 0.3f), Crest = new Color(0.75f, 0.1f, 0.08f);

        public static string Title(EliteTrait trait)
        {
            switch (trait)
            {
                case EliteTrait.Quick: return "быстрый";
                case EliteTrait.Guarded: return "стойкий";
                case EliteTrait.Enraged: return "яростный";
                case EliteTrait.Rallying: return "вожак";
                default: return "";
            }
        }

        /// <summary>The name over its bar: «Элитный скелет — быстрый».</summary>
        public static string Name(EnemyKind kind, EliteTrait trait) =>
            (kind == EnemyKind.Ghoul ? "Элитный упырь" : "Элитный скелет") + " — " + Title(trait);

        /// <summary>Its body's colour (before the bones are made: ApplyLook).</summary>
        public static Color Tint(EnemyKind kind) => Color.Lerp(Enemies.Of(kind).Body, Gold, 0.45f);

        /// <summary>The look of an elite and the name over its bar, or the brute's name: on every peer.</summary>
        public static void Mark(ActiveRagdoll ragdoll, EnemyKind kind, EliteTrait trait)
        {
            if (ragdoll == null) return;
            if (trait != EliteTrait.None)
            {
                // A red crest from the brow to the back of the head, and a red band on the sword arm.
                var head = ragdoll.Part(BodyPartId.Head);
                var crest = SwordBuilder.Visual(head.transform, "Elite Crest", PrimitiveType.Cube, new Vector3(0f, 0.17f, -0.01f), new Vector3(0.035f, 0.09f, 0.24f), Quaternion.identity, Crest, false);
                crest.layer = head.gameObject.layer;
                var arm = ragdoll.Part(BodyPartId.UpperArmR);
                var band = SwordBuilder.Visual(arm.transform, "Elite Band", PrimitiveType.Cylinder, new Vector3(0f, -0.1f, 0f), new Vector3(0.11f, 0.025f, 0.11f), Quaternion.identity, Crest, false);
                band.layer = arm.gameObject.layer;
                if (ragdoll.TryGetComponent<Phazeless.Looks.KayKitBody>(out var model))
                {
                    model.Fit(crest.transform, BodyPartId.Head);
                    model.Fit(band.transform, BodyPartId.UpperArmR);
                }
            }
            string text = trait != EliteTrait.None ? Name(kind, trait) : kind == EnemyKind.Brute ? "Громила" : null;
            if (text == null || ragdoll.GetComponent<EnemyNameplate>() != null) return;
            ragdoll.gameObject.AddComponent<EnemyNameplate>().Text = text;
        }

        /// <summary>What its trait makes of it: where it is decided (offline, a co-op host). After the difficulty's row.</summary>
        public static void Make(SkeletonBrain brain, EliteTrait trait)
        {
            if (brain == null || trait == EliteTrait.None) return;
            brain.Elite = trait;
            var health = brain.GetComponent<Health>();
            if (health != null) health.MaxHealth *= Health;
            switch (trait)
            {
                case EliteTrait.Quick:
                    brain.SwingSpeed *= QuickSwing;
                    if (brain.TryGetComponent<CharacterIntentDriver>(out var driver))
                    {
                        driver.WalkSpeed *= QuickPace;
                        driver.RunSpeed *= QuickPace;
                    }
                    break;
                case EliteTrait.Guarded:
                    brain.Skill = Mathf.Min(1f, brain.Skill + GuardedSkill);
                    if (health != null)
                    {
                        health.PoiseRules.LossPerBlunt *= GuardedPoise;
                        health.PoiseRules.LossPerPenetrating *= GuardedPoise;
                    }
                    if (brain.TryGetComponent<SwordArmController>(out var arm)) arm.GuardWearFactor *= GuardedWear;
                    break;
            }
        }
    }

    public partial class SkeletonBrain
    {
        /// <summary>Its elite trait, if it is one (<see cref="Elites"/>).</summary>
        public EliteTrait Elite { get; internal set; }
        /// <summary>An enraged elite has flown into its rage; rallies a leader has made.</summary>
        public bool Raging { get; private set; }
        public int Rallies { get; private set; }

        float _rallyIn = 2f;

        /// <summary>Each frame of the fight: the rage and the rally.</summary>
        void KeepUpTheElite(float dt)
        {
            if (Elite == EliteTrait.Enraged && !Raging && _health != null && Mathf.Min(_health.Wounds, _health.Daze) <= Elites.RageAt * _health.MaxHealth)
            {
                Raging = true;
                SwingSpeed *= Elites.RageSwing;
                Drive = 1f;
                Pressing = true;
                EnemyCues.Raise(_health, EnemyCue.Rage, 0.8f);
            }
            if (Raging)
            {
                Drive = Mathf.Max(Drive, 0.8f);
                Pressing = true;
            }
            if (Elite != EliteTrait.Rallying) return;
            _rallyIn -= dt;
            if (_rallyIn > 0f) return;
            _rallyIn = Elites.RallyEvery;
            Rallies++;
            EnemyCues.Raise(_health, EnemyCue.Rage, 0.5f);
            var self = _ragdoll.Pelvis.position;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var other = all[i];
                if (other == null || other == _health || other.IsDead || other.Faction != _health.Faction || other.gameObject.scene != gameObject.scene) continue;
                if (!other.TryGetComponent<SkeletonBrain>(out var friend) || friend.Target == null) continue;
                var d = other.Ragdoll.Pelvis.position - self;
                d.y = 0f;
                if (d.magnitude > Elites.RallyReach) continue;
                friend.Rallied();
            }
        }

        void Rallied()
        {
            Drive = 1f;
            Pressing = true;
        }
    }
}
