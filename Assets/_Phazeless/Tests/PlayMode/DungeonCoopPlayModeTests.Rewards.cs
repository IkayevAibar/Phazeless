using System.Collections;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using Phazeless.Net;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The rewards between rooms in co-op (RunRewards on the host, phz.reward and phz.choose): every
    /// player its own offer, the host checks every choice (forged, repeated, another's, from afar, of a
    /// floor that is gone, while down), two at once, upgrades on the client's body and on to the next
    /// floor, a late joiner, leaving with the cards open, a new floor or run under the cards, the host leaving.
    /// </summary>
    public partial class DungeonCoopPlayModeTests
    {
        static RunRewards RewardsOf(Peer peer) => peer.Bootstrap.Rewards;

        /// <summary>A scripted player that walks round walls on its own peer's grid to a point (within <see cref="Near"/>).</summary>
        sealed class Walker
        {
            public System.Func<Vector3?> Towards = () => null;
            public float Near = 0.5f;

            public System.Func<GameObject, System.Func<float, CharacterIntent>> Make(Peer peer) => body => dt =>
            {
                var intent = new CharacterIntent();
                var at = Towards();
                if (!at.HasValue || body == null) return intent;
                var self = body.GetComponent<ActiveRagdoll>().Pelvis.position;
                var goal = at.Value;
                var next = goal;
                var nav = peer.Run.Nav;
                if (nav != null && nav.TryGetNextWaypoint(new Vector2(self.x, self.z), new Vector2(goal.x, goal.z), out var wp)) next = new Vector3(wp.x, 0f, wp.y);
                var to = next - self;
                to.y = 0f;
                var left = goal - self;
                left.y = 0f;
                if (left.magnitude > Near && to.sqrMagnitude > 1e-4f) intent.Move = new Vector2(to.x, to.z).normalized * 0.8f;
                intent.HasAim = true;
                intent.AimPoint = new Vector3(next.x, self.y, next.z);
                return intent;
            };
        }

        static int RewardRoom(Peer host, int from = 0)
        {
            for (int r = from; r < host.Run.Layout.Rooms.Count; r++) if (RewardsOf(host).HasReward(r)) return r;
            return -1;
        }

        static void ClearRoomOnHost(Peer host, int room)
        {
            var by = host.Session.LocalPlayer.Body;
            foreach (var s in host.Run.Skeletons[room])
            {
                var h = s.GetComponent<Health>();
                if (h.IsDead) continue;
                var hit = new HitInfo { Part = BodyPartId.Chest, Point = h.Ragdoll.Pelvis.position, Damage = 1e5f, Attacker = by };
                h.ApplyHit(in hit);
            }
        }

        IEnumerator HostAndClientWithEnemies(Walker hostSteer, Walker clientSteer, System.Action<Peer, Peer> made)
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 21, rooms: 3);
            var client = MakePeer("Client", ownPhysics: true, seed: 3);
            Drive(host, hostSteer != null ? hostSteer.Make(host) : null);
            Drive(client, clientSteer != null ? clientSteer.Make(client) : null);
            yield return StartHost(host);
            yield return Join(host, client);
            yield return RunFor(0.5f);
            made(host, client);
        }

        static int SlotOf(NetCharacter c) => c.Info.Slot;

        [UnityTest]
        public IEnumerator DungeonCoop_Rewards_EveryPlayerItsOwnOffer_TheHostChecksEveryChoice_TwoAtOnce()
        {
            var hostSteer = new Walker();
            var clientSteer = new Walker();
            Peer host = null, client = null;
            yield return HostAndClientWithEnemies(hostSteer, clientSteer, (h, c) => { host = h; client = c; });
            var hostRewards = RewardsOf(host);
            var clientRewards = RewardsOf(client);
            var his = OnHost(host, client);
            var mine = host.Session.LocalPlayer;
            int room = RewardRoom(host);
            Assert.That(room, Is.GreaterThan(0));
            Assert.IsTrue(clientRewards.SendChoice != null, "the client decides by itself");

            // The client's player is down when the room is cleared: it gets an offer all the same.
            KillOnHost(his);
            ClearRoomOnHost(host, room);
            yield return RunFor(0.3f);
            var hostOffer = hostRewards.Of(SlotOf(mine)).In(room);
            var hisOffer = hostRewards.Of(SlotOf(his)).In(room);
            Assert.IsNotNull(hostOffer, "no offer for the host's player");
            Assert.IsNotNull(hisOffer, "no offer for the client's player (it is down)");
            Assert.AreEqual(RewardCard.Heal, hisOffer.Cards[0], "one who is down is offered no healing first");
            yield return RunUntil(() => clientRewards.Mine.In(room) != null, 3f);
            var told = clientRewards.Mine.In(room);
            Assert.IsNotNull(told, "the client was not told its offer");
            CollectionAssert.AreEqual(hisOffer.Cards, told.Cards, "the client was told other cards");
            Assert.AreEqual(SlotOf(his), clientRewards.LocalSlot);
            Assert.IsNull(clientRewards.Of(SlotOf(mine)).In(room), "the client was told the host's offer");
            yield return RunUntil(() => clientRewards.AltarIn(room) != null, 2f);
            Assert.IsNotNull(clientRewards.AltarIn(room), "no altar on the client");
            Assert.IsTrue(clientRewards.AltarIn(room).Lit);

            // Down: refused; and the host cannot take the client's card for it.
            Assert.AreEqual(RewardRefusal.Down, hostRewards.Choose(SlotOf(his), room, 0, his.Health, 100f));
            Assert.AreEqual(RewardRefusal.Down, hostRewards.Choose(SlotOf(his), room, 0, mine.Health, 100f), "another's body took a card");
            his.Health.Revive(RunDefaults.RaiseHealthFraction); // raised (as a friend would)
            yield return RunFor(2f);

            // Forged and wrong choices from the client, from afar.
            var net = client.Net.Rewards;
            int refused = host.Net.Rewards.ChoicesRefused;
            net.SendRawForTests(client.Net.BuiltEpoch, (byte)room, 0); // too far
            net.SendRawForTests(client.Net.BuiltEpoch, 0, 0); // a room without an offer
            net.SendRawForTests(client.Net.BuiltEpoch, (byte)room, 9); // no such card
            net.SendRawForTests(client.Net.BuiltEpoch + 7, (byte)room, 0); // a floor that is not
            net.SendRawForTests(client.Net.BuiltEpoch, (byte)room, 0, wrongSize: true);
            net.ForgeForTests();
            yield return WaitUntil(() => host.Net.Rewards.ChoicesRefused >= refused + 4 && host.Net.Rewards.Malformed >= 1 && host.Net.Rewards.Forged >= 1, 5f, "the forged choices");
            Assert.AreEqual(refused + 4, host.Net.Rewards.ChoicesRefused);
            Assert.AreEqual(1, host.Net.Rewards.Malformed);
            Assert.AreEqual(1, host.Net.Rewards.Forged);
            Assert.IsTrue(hisOffer.Open, "a forged choice took a card");
            Assert.AreEqual(0, hostRewards.Of(SlotOf(his)).Have.Total + hostRewards.Of(SlotOf(his)).Heals);

            // Both walk to the altar and choose in the same frame.
            hisOffer.Cards[0] = RewardCard.Of(UpgradeId.Vigour);
            hostOffer.Cards[0] = RewardCard.Of(UpgradeId.HeavyHand);
            host.Net.Rewards.Send(client.Session.Manager.LocalClientId);
            var altar = hostRewards.AltarAt(room);
            hostSteer.Towards = () => altar + new Vector3(0.6f, 0f, 0f);
            clientSteer.Towards = () => altar - new Vector3(0.6f, 0f, 0f);
            yield return RunUntil(() => hostRewards.AtAltar(mine.Health, room, -0.4f) && hostRewards.AtAltar(his.Health, room, -0.4f), 20f);
            hostSteer.Towards = clientSteer.Towards = () => null;
            Assert.IsTrue(hostRewards.AtAltar(his.Health, room), "the client's player did not get to the altar");
            yield return RunUntil(() => clientRewards.Mine.In(room).Cards[0].Equals(RewardCard.Of(UpgradeId.Vigour)), 2f);
            float maxBefore = his.Health.MaxHealth;
            Assert.AreEqual(RewardRefusal.None, clientRewards.Ask(room, 0));
            Assert.AreEqual(RewardRefusal.None, hostRewards.Ask(room, 0));
            Assert.AreEqual(RewardRefusal.None, clientRewards.Ask(room, 0), "asking twice"); // (sent: the host says no)
            yield return RunUntil(() => !hisOffer.Open, 3f);
            Assert.AreEqual(0, hisOffer.Taken, "the client's choice was not given");
            Assert.AreEqual(0, hostOffer.Taken, "the host's choice was not given");
            Assert.AreEqual(1, hostRewards.Of(SlotOf(his)).Have.Count(UpgradeId.Vigour));
            Assert.AreEqual(1, hostRewards.Of(SlotOf(mine)).Have.Count(UpgradeId.HeavyHand));
            Assert.AreEqual(0, hostRewards.Of(SlotOf(mine)).Have.Count(UpgradeId.Vigour), "one's card went to the other");
            Assert.AreEqual(maxBefore * 1.25f, his.Health.MaxHealth, 0.01f, "the upgrade is not on the client's body");
            Assert.AreEqual(1.15f, mine.SwordArm.StrikeBonus, 1e-5f);
            yield return WaitUntil(() => host.Net.Rewards.ChoicesRefused >= refused + 5, 3f, "the second ask's refusal");
            Assert.AreEqual(RewardRefusal.Taken, host.Net.Rewards.LastRefusal, "asking twice gave twice");
            Assert.AreEqual(1, hostRewards.Of(SlotOf(his)).Have.Total);
            // The client is told, and sees it.
            yield return RunUntil(() => clientRewards.Mine.Have.Count(UpgradeId.Vigour) == 1 && !clientRewards.Mine.In(room).Open, 3f);
            Assert.AreEqual(1, clientRewards.Mine.Have.Count(UpgradeId.Vigour), "the client was not told its upgrade");
            Assert.IsFalse(clientRewards.AltarIn(room).Lit, "the client's altar burns after its choice");
            var shown = client.Session.LocalPlayer;
            yield return RunUntil(() => Mathf.Abs(shown.Health.MaxHealth - his.Health.MaxHealth) < 0.01f, 2f);
            Assert.AreEqual(his.Health.MaxHealth, shown.Health.MaxHealth, 0.01f, "the client does not see its new health");
            Assert.AreEqual(RewardRefusal.Taken, hostRewards.Choose(SlotOf(his), room, 1, his.Health, 100f));

            // The next floor: both bodies are new, the upgrades are on them, the offers are gone everywhere.
            host.Run.NextFloor();
            yield return WaitUntil(() => client.Net.BuiltEpoch == host.Net.Epoch && client.Session.LocalPlayer != null && client.Session.LocalPlayer.HasPose, 15f, "the next floor on the client");
            yield return RunFor(0.5f);
            his = OnHost(host, client);
            mine = host.Session.LocalPlayer;
            Assert.AreEqual(maxBefore * 1.25f, his.Health.MaxHealth, 0.01f, "the client's next body lost its upgrade");
            Assert.AreEqual(1.15f, mine.SwordArm.StrikeBonus, 1e-5f, "the host's next body lost its upgrade");
            Assert.AreEqual(0, clientRewards.Mine.Offers.Count, "the client kept an offer of the old floor");
            Assert.AreEqual(1, clientRewards.Mine.Have.Count(UpgradeId.Vigour));

            // The host goes: the client plays on alone, with its upgrade.
            host.Net.Disconnect();
            yield return WaitUntil(() => client.Net.State == NetSessionState.Offline && client.Bootstrap.Player != null, 25f, "the client offline again");
            yield return RunFor(0.5f);
            Assert.AreEqual(1, clientRewards.Mine.Have.Count(UpgradeId.Vigour), "the client lost its upgrade with the host");
            Assert.AreEqual(0, clientRewards.LocalSlot);
            Assert.IsNull(clientRewards.SendChoice);
            Assert.AreEqual(client.Bootstrap.PlayerHealth * 1.25f, client.Bootstrap.Player.GetComponent<Health>().MaxHealth, 0.01f, "the offline body is not upgraded");
            AssertNoErrors("rewards in co-op");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_Rewards_ALateJoiner_GetsNothingOfOldRooms_LeavingWithTheCardsOpen_ANewRunUnderThem()
        {
            Peer host = null, client = null;
            var clientSteer = new Walker();
            yield return HostAndClientWithEnemies(null, clientSteer, (h, c) => { host = h; client = c; });
            var hostRewards = RewardsOf(host);
            int first = RewardRoom(host);
            int second = RewardRoom(host, first + 1);
            Assert.That(second, Is.GreaterThan(first));
            ClearRoomOnHost(host, first);
            yield return RunUntil(() => RewardsOf(client).Mine.In(first) != null, 3f);

            // The client's player walks to the altar and opens its cards: in co-op the world goes on.
            var screen = client.Bootstrap.RewardScreen;
            screen.ReadKeys = false;
            screen.Draw = false;
            var firstAltar = hostRewards.AltarAt(first);
            clientSteer.Towards = () => firstAltar;
            yield return RunUntil(() => screen.InReach == first, 25f);
            Assert.AreEqual(first, screen.InReach, "the client's player did not get to the altar");
            clientSteer.Towards = () => null;
            Assert.IsTrue(screen.Open(first));
            Assert.AreEqual(1f, Time.timeScale, "the cards stopped the world in co-op");
            Assert.IsFalse(screen.StoppedTheWorld);

            // A late joiner: nothing of the room cleared before it came; the next room is its too.
            var late = MakePeer("Late", ownPhysics: true, seed: 77);
            var lateSteer = new Walker();
            Drive(late, lateSteer.Make(late));
            yield return Join(host, late);
            yield return RunFor(0.5f);
            var lateOnHost = OnHost(host, late);
            Assert.IsNull(hostRewards.Of(SlotOf(lateOnHost)).In(first), "a late joiner got an offer of a room cleared before it came");
            Assert.AreEqual(0, RewardsOf(late).Mine.Offers.Count);
            ClearRoomOnHost(host, second);
            yield return RunUntil(() => RewardsOf(late).Mine.In(second) != null, 3f);
            Assert.IsNotNull(RewardsOf(late).Mine.In(second), "the late joiner got nothing of the room cleared with it there");
            Assert.IsNotNull(hostRewards.Of(SlotOf(OnHost(host, client))).In(second));

            // The late joiner walks to that altar, opens its cards and leaves: closed, its slot forgotten on the host.
            var lateScreen = late.Bootstrap.RewardScreen;
            lateScreen.ReadKeys = false;
            lateScreen.Draw = false;
            var secondAltar = hostRewards.AltarAt(second);
            lateSteer.Towards = () => secondAltar;
            // (Its screen's prompt waits while the other client's cards hold the input: one process, one keyboard.)
            yield return RunUntil(() => RewardsOf(late).OfferInReach() == second, 40f);
            Assert.AreEqual(second, RewardsOf(late).OfferInReach(), "the late joiner did not get to the altar");
            Assert.IsTrue(lateScreen.Open(second));
            Assert.IsTrue(screen.IsOpen, "the client's cards closed by themselves");
            int lateSlot = SlotOf(lateOnHost);
            late.Net.Disconnect();
            yield return WaitUntil(() => late.Net.State == NetSessionState.Offline, 15f, "the late joiner gone");
            yield return RunFor(0.5f);
            Assert.IsFalse(lateScreen.IsOpen, "the cards stayed open after leaving");
            Assert.AreEqual(1f, Time.timeScale, "leaving left the game stopped");
            Assert.IsNull(hostRewards.Of(lateSlot).In(second), "the host kept the offer of one who left");

            // A new run under the client's open cards: closed, nothing left of the old run.
            Assert.IsTrue(screen.IsOpen);
            Assert.IsTrue(host.Net.NewRun());
            yield return WaitUntil(() => client.Net.BuiltEpoch == host.Net.Epoch && client.Session.LocalPlayer != null, 15f, "the new run on the client");
            yield return RunFor(0.5f);
            Assert.IsFalse(screen.IsOpen, "the cards outlived the run");
            Assert.AreEqual(0, RewardsOf(client).Mine.Offers.Count);
            Assert.IsTrue(RewardsOf(client).Mine.Have.IsEmpty);
            for (int s = 0; s < RunRecord.Slots; s++) Assert.AreEqual(0, hostRewards.Of(s).Offers.Count, "an offer survived the new run");
            AssertNoErrors("late joiner and leaving");
        }
    }
}
