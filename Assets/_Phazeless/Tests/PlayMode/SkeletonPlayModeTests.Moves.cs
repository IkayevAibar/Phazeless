using System.Collections;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The kick (RMB) of the Committed mode, through the intent as a player's input reaches the body (CharacterIntentDriver.Apply -> PlayerMoves). Same fixture as
    /// SkeletonPlayModeTests. Distances are measured on the pelvis.
    /// </summary>
    public partial class SkeletonPlayModeTests
    {
        /// <summary>The intent of a test character whose one-shots go out once, the frame after they are set.</summary>
        sealed class Presses
        {
            public Vector2 Move;
            public bool Attack;
            public Fighter FaceTo;
            public Vector3? FacePoint;
            bool _kick;
            public void Kick() => _kick = true;

            public System.Func<float, CharacterIntent> Source(Fighter who) => dt =>
            {
                var aim = FaceTo != null ? FaceTo.Position : FacePoint ?? who.Position + who.Ragdoll.FacingDirection * 3f;
                var i = new CharacterIntent { Move = Move, Attack = Attack, HasAim = true, AimPoint = aim, Kick = _kick };
                _kick = false;
                return i;
            };
        }

        static Presses Drive(Fighter who)
        {
            var p = new Presses();
            who.Feed.Source = p.Source(who);
            return p;
        }

        static float Level(Vector3 a, Vector3 b) { a.y = b.y = 0f; return Vector3.Distance(a, b); }

        static IEnumerator Wait(float seconds)
        {
            double end = EndOf(seconds);
            while (Time.timeAsDouble < end) yield return null;
        }

        static float Upright(Fighter f) => Vector3.Dot(f.Ragdoll.Part(BodyPartId.Chest).Body.rotation * Vector3.up, Vector3.up);

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Kick_NotInTheFreeAimMode()
        {
            var p = MakeCharacter("Kicker", Vector3.zero, 0f, Faction.Players);
            var keys = Drive(p);
            yield return Wait(1f);
            var from = p.Position;
            keys.Kick();
            yield return Wait(0.8f);
            Assert.IsNull(p.Go.GetComponent<PlayerMoves>());
            Assert.That(Level(p.Position, from), Is.LessThan(0.3f));
        }
    }
}
