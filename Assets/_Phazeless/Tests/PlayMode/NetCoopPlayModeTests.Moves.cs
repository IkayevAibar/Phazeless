using System.Collections;
using NUnit.Framework;
using Phazeless.Combat;
using Phazeless.Net;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The kick of a co-op client (a press in its intent, made by the host, seen by the client) and a
    /// run's cards (decided on the host, seen and heard on the client).
    /// </summary>
    public partial class NetCoopPlayModeTests
    {
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Coop_AClientsCards_CritAndLightning_AreDecidedOnTheHost_AndTheClientSeesThem()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, client);
            var mine = client.Session.LocalPlayer;
            var body = On(host, mine);
            var dummy = DummyOf(host);
            var shown = On(client, dummy);
            // The cards are laid on the client's body on the host (as RunRewards does); the dice always fire.
            var set = new Phazeless.Dungeon.UpgradeSet();
            set.Add(Phazeless.Dungeon.UpgradeId.Crit);
            set.Add(Phazeless.Dungeon.UpgradeId.Lightning);
            var upgrades = Phazeless.Dungeon.PlayerUpgrades.Apply(body.Body, set);
            Assert.IsNotNull(upgrades);
            PlayerMoves.Roll = () => 0f;
            try
            {
                int critsSeen = 0, boltsSeen = 0;
                shown.Health.Damaged += (hit, d) =>
                {
                    if ((hit.Mark & HitMark.Crit) != 0) critsSeen++;
                    if ((hit.Mark & HitMark.Lightning) != 0) boltsSeen++;
                };
                yield return Run(1f);
                var at = dummy.Ragdoll.Pelvis.position;
                mine.Bot.Script = new BotScript { Hunt = true, Target = new Vector2(at.x, at.z), StartDelay = mine.Bot.Elapsed };
                yield return RunUntil(() => upgrades.Moves.Crits > 0 && upgrades.Moves.Bolts > 0 && critsSeen > 0 && boltsSeen > 0 && mine.PerksTold >= 2, 20f);
                Debug.Log($"[TEST] coop cards: on the host crits {upgrades.Moves.Crits}, bolts {upgrades.Moves.Bolts}; the client saw {critsSeen} critical number(s), {boltsSeen} bolt number(s), was told {mine.PerksTold} card effect(s)");
                Assert.That(upgrades.Moves.Crits, Is.GreaterThan(0), "no critical blow on the host in 20 s");
                Assert.That(upgrades.Moves.Bolts, Is.GreaterThan(0), "no bolt on the host in 20 s");
                Assert.That(critsSeen, Is.GreaterThan(0), "the client never saw a critical blow's number");
                Assert.That(boltsSeen, Is.GreaterThan(0), "the client never saw a bolt's number");
                Assert.That(mine.PerksTold, Is.GreaterThanOrEqualTo(2), "the client was not told of the cards' effects (sound, flash)");
                Assert.IsNull(mine.Body.GetComponent<PlayerMoves>(), "the client's own copy decided something");
                LogErrorsSeen("coop cards");
            }
            finally { PlayerMoves.Roll = null; }
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Coop_AClientsTab_ChangesItsStanceOnTheHost_AndEveryPeerShowsIt()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, client);
            var mine = client.Session.LocalPlayer;
            var body = On(host, mine);
            var set = new Phazeless.Dungeon.UpgradeSet();
            set.Add(Phazeless.Dungeon.UpgradeId.StanceStorm);
            var upgrades = Phazeless.Dungeon.PlayerUpgrades.Apply(body.Body, set);
            Assert.IsNotNull(upgrades);
            yield return Run(0.5f);
            Assert.AreEqual(Stance.Normal, body.SwordArm.Stance);
            int told = mine.PerksTold;
            mine.Bot.PressStance();
            yield return RunUntil(() => body.SwordArm.Stance == Stance.Storm && mine.SwordArm.Stance == Stance.Storm, 5f);
            Debug.Log($"[TEST] coop stance: on the host {body.SwordArm.Stance} (swing {body.SwordArm.Swing.Stance}), on the client {mine.SwordArm.Stance}, told {mine.PerksTold - told} effect(s)");
            Assert.AreEqual(Stance.Storm, body.SwordArm.Stance, "the client's Tab did not change its stance on the host");
            Assert.AreEqual(Stance.Storm, body.SwordArm.Swing.Stance, "the host's swing does not go by the stance");
            Assert.AreEqual(Stance.Storm, mine.SwordArm.Stance, "the client does not show its own stance");
            Assert.AreEqual(Stance.Storm, On(host, mine).Info.Stance);
            yield return RunUntil(() => mine.PerksTold > told, 3f);
            Assert.That(mine.PerksTold, Is.GreaterThan(told), "the change of stance was not shown on the client");
            Assert.AreEqual(Stance.Storm, set.Stance, "the run did not keep the client's stance for the next floor");
            // Tab again: back to the normal stance (the only other one it has).
            mine.Bot.PressStance();
            yield return RunUntil(() => body.SwordArm.Stance == Stance.Normal && mine.SwordArm.Stance == Stance.Normal, 5f);
            Assert.AreEqual(Stance.Normal, mine.SwordArm.Stance, "the second Tab did not go round");
            LogErrorsSeen("coop stance");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Coop_AClientsKick_PushesTheDummy_OnTheHost_AndTheClientSeesIt()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, client);
            var mine = client.Session.LocalPlayer;
            var body = On(host, mine);
            var dummy = DummyOf(host);
            var shown = On(client, dummy);
            yield return Run(1f);
            // Walk up to the dummy, stop a step short of it, face it.
            var at = dummy.Ragdoll.Pelvis.position;
            var start = body.Ragdoll.Pelvis.position;
            var way = new Vector2(at.x - start.x, at.z - start.z).normalized;
            mine.Bot.Script = new BotScript { Direction = way, WalkSeconds = 30f, StartDelay = mine.Bot.Elapsed };
            yield return RunUntil(() => { var d = at - body.Ragdoll.Pelvis.position; d.y = 0f; return d.magnitude < 1.2f; }, 15f);
            mine.Bot.Script = new BotScript { Hunt = true, Target = new Vector2(at.x, at.z), Reach = 5f, StartDelay = 1000f };
            yield return Run(0.8f);
            var from = dummy.Ragdoll.Pelvis.position;
            float hp = dummy.Health.Current;
            mine.Bot.PressKick();
            yield return Run(1.5f);
            var moves = body.Body.GetComponent<PlayerMoves>();
            Assert.IsNotNull(moves, "the host made no kick");
            Assert.AreEqual(1, moves.Kicks);
            var d1 = dummy.Ragdoll.Pelvis.position - from; d1.y = 0f;
            yield return Run(0.5f);
            Debug.Log($"[TEST] coop kick: kicks landed {moves.KicksLanded}, the dummy went {N(d1.magnitude)} m and lost {N(hp - dummy.Health.Current)}; on the client it stands {N(Vector3.Distance(shown.Ragdoll.Pelvis.transform.position, dummy.Ragdoll.Pelvis.position))} m from the host's");
            Assert.AreEqual(1, moves.KicksLanded, "the kick missed the dummy");
            Assert.That(d1.magnitude, Is.GreaterThan(0.15f), "the kick did not push the dummy");
            Assert.AreEqual(hp, dummy.Health.Current, "the kick hurt the dummy");
            Assert.That(Vector3.Distance(shown.Ragdoll.Pelvis.transform.position, dummy.Ragdoll.Pelvis.position), Is.LessThan(0.3f));
            yield return WaitUntil(() => shown.Health.Current == dummy.Health.Current, 5f, "the client to agree on the dummy's health");
            LogErrorsSeen("coop kick");
        }
    }
}