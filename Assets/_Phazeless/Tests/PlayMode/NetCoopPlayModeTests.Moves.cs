using System.Collections;
using NUnit.Framework;
using Phazeless.Combat;
using Phazeless.Net;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>The dash and the kick of a co-op client: a press in its intent, made by the host, seen by the client.</summary>
    public partial class NetCoopPlayModeTests
    {
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Coop_AClientsDash_IsMadeByTheHost_AndTheClientSeesItsBodyGo()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, client);
            var mine = client.Session.LocalPlayer;
            var body = On(host, mine);
            yield return Run(1f);
            var from = body.Ragdoll.Pelvis.position;
            var shownFrom = mine.Ragdoll.Pelvis.transform.position;
            // Walk one way and press dash once: one dash, however many packets carry the count.
            mine.Bot.Script = new BotScript { Direction = new Vector2(1f, 0f), WalkSeconds = 0.6f, StartDelay = mine.Bot.Elapsed };
            yield return Run(0.1f);
            mine.Bot.PressDash();
            yield return Run(1.2f);
            var moves = body.Body.GetComponent<PlayerMoves>();
            Assert.IsNotNull(moves, "the host made no dash");
            Assert.AreEqual(1, moves.Dashes, "one press, one dash");
            float went = body.Ragdoll.Pelvis.position.x - from.x;
            yield return Run(0.5f);
            float seen = mine.Ragdoll.Pelvis.transform.position.x - shownFrom.x;
            Debug.Log($"[TEST] coop dash: the host's body went {N(went)} m, the client saw {N(seen)} m");
            Assert.That(went, Is.GreaterThan(2.5f), "walk 0.6 s and a dash");
            Assert.That(seen, Is.EqualTo(went).Within(0.4f));
            Assert.IsNull(mine.Body.GetComponent<PlayerMoves>(), "the client's own copy dashed");
            LogErrorsSeen("coop dash");
        }
    }
}
