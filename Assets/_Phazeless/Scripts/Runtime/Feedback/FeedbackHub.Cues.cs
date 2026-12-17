using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Feedback
{
    /// <summary>
    /// What an enemy shows of a blow before it comes (<see cref="EnemyCues"/>): a glint on the weapon
    /// that swells until the blow can hurt, and a sound; the shock of a slam as dust, a thud and a
    /// ring on the floor. The same on a co-op client, which is told by the host.
    /// </summary>
    public sealed partial class FeedbackHub
    {
        static readonly Color GlintWhite = new Color(1f, 0.95f, 0.75f), GlintRed = new Color(1f, 0.35f, 0.15f), ShockDust = new Color(0.9f, 0.75f, 0.5f);

        /// <summary>Cues shown here so far (tests).</summary>
        public int CuesShown { get; private set; }

        void OnEnable() => EnemyCues.Raised += OnCue;
        void OnDisable() => EnemyCues.Raised -= OnCue;

        void OnCue(Health who, EnemyCue cue, float seconds)
        {
            if (this == null || who == null || who.gameObject.scene != gameObject.scene || who.Ragdoll == null || who.Ragdoll.Parts == null) return;
            CuesShown++;
            var body = who.Ragdoll;
            var chest = body.Part(BodyPartId.Chest).transform;
            var arm = who.GetComponent<SwordArmController>();
            var sword = arm != null && arm.Sword != null && !arm.EmptyHanded ? arm.Sword : null;
            bool effects = Presenting && Rules.Effects;
            switch (cue)
            {
                case EnemyCue.Shock:
                {
                    var at = body.HasGround ? new Vector3(chest.position.x, body.GroundPoint.y, chest.position.z) : chest.position;
                    var forward = body.Pelvis.rotation * Vector3.forward;
                    forward.y = 0f;
                    at += forward.normalized * 0.9f;
                    Tell(who, new Told { Sound = SoundKind.Fall, Point = at, Strength = 1f, Particles = ParticleKind.Dust, KickStrength = 1f, KickIf = LocalNear(at, 3.5f) }, 0f);
                    if (effects) CueGlint.Show(transform, transform.InverseTransformPoint(at + Vector3.up * 0.02f), ShockDust, 0.45f, 4.5f, ring: true);
                    return;
                }
                case EnemyCue.Stuck:
                    Tell(who, new Told { Sound = SoundKind.Wood, Point = sword != null ? sword.TipPosition : chest.position, Strength = 0.7f, Particles = ParticleKind.Dust }, 0f);
                    return;
                case EnemyCue.Roar:
                case EnemyCue.Rage:
                {
                    var head = body.Part(BodyPartId.Head).transform;
                    Tell(who, new Told { Sound = SoundKind.GuardBroken, Point = head.position, Strength = 1f, KickStrength = cue == EnemyCue.Roar ? 0.8f : 0f, KickIf = LocalNear(head.position, 6f) }, 0f);
                    if (effects) CueGlint.Show(head, new Vector3(0f, 0.12f, 0.12f), GlintRed, Mathf.Max(0.6f, seconds), cue == EnemyCue.Roar ? 0.45f : 0.25f);
                    return;
                }
            }
            // A blow that is coming: the glint on the weapon's head (or on the fist, the chest), and a ring of steel.
            bool big = cue == EnemyCue.Slam || cue == EnemyCue.Lunge || cue == EnemyCue.Sweep;
            var on = sword != null ? sword.transform : chest;
            var local = sword != null ? new Vector3(0f, 0f, sword.Length * 0.92f) : new Vector3(0f, 0.1f, 0.2f);
            float size = cue == EnemyCue.Shove ? 0.12f : big ? 0.32f : 0.2f;
            if (effects) CueGlint.Show(on, local, big ? GlintRed : GlintWhite, Mathf.Max(0.2f, seconds), size);
            Tell(who, new Told { Sound = cue == EnemyCue.Shove ? SoundKind.Wood : SoundKind.BladeOnBlade, Point = on.TransformPoint(local), Strength = big ? 0.55f : 0.3f }, 0f);
        }

        /// <summary>The local player, if it is within this far of a point (for the camera's kick).</summary>
        Health LocalNear(Vector3 at, float within)
        {
            var me = LocalPlayer;
            if (me == null || me.Ragdoll == null) return null;
            var d = me.Ragdoll.Pelvis.position - at;
            d.y = 0f;
            return d.magnitude <= within ? me : null;
        }
    }
}
