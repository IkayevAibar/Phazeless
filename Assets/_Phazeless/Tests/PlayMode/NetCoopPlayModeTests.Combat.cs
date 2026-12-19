using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Net;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>Co-op combat: real sword blows, death and revival of players, the swing at the release.</summary>
    public partial class NetCoopPlayModeTests
    {
        /// <summary>Let the game run until the condition holds, but no longer than this (game time).</summary>
        static IEnumerator RunUntil(System.Func<bool> condition, float gameSeconds, System.Action eachFrame = null)
        {
            double end = Time.timeAsDouble + gameSeconds;
            while (!condition() && Time.timeAsDouble < end)
            {
                yield return null;
                eachFrame?.Invoke();
            }
        }

        static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            a.y = b.y = 0f;
            return Vector3.Distance(a, b);
        }

        /// <summary>
        /// <paramref name="bot"/> (on the peer that owns the attacker) walks its character up to
        /// the victim and cuts at it. Nothing else touches anybody's health: whatever the victim
        /// loses on the host must have come from the attacker's blade there, and the client must
        /// see the same blows and the same health.
        /// <paramref name="counts"/> (optional) says, when a blow lands, whether it is one the test
        /// is about; it goes on until one is. The others must add up all the same.
        /// </summary>
        IEnumerator LandABlow(Peer host, Peer client, NetCharacter attacker, ScriptedIntentBot bot, NetCharacter victim, string what, System.Func<bool> counts = null)
        {
            Assert.IsNotNull(bot, what + ": the attacker has no bot on the peer that owns it");
            var shownVictim = On(client, victim);
            var blade = attacker.SwordArm.Sword;
            var swordHits = new List<(HitInfo hit, Health target, float final)>();
            var hostDamage = new List<(HitInfo hit, float final)>();
            var clientDamage = new List<(HitInfo hit, float final)>();
            bool landed = false;
            blade.Hit += (hit, target, final) =>
            {
                swordHits.Add((hit, target, final));
                landed |= counts == null || counts();
            };
            victim.Health.Damaged += (hit, final) => hostDamage.Add((hit, final));
            shownVictim.Health.Damaged += (hit, final) => clientDamage.Add((hit, final));

            float before = victim.Health.Current;
            Assert.AreEqual(before, shownVictim.Health.Current, what + ": the victim's health differs on the client before anything happened");
            Assert.IsTrue(blade.AppliesDamage, what + ": the host's blade does no damage");
            Assert.IsFalse(On(client, attacker).SwordArm.Sword.AppliesDamage, what + ": the client's copy of the blade does damage");

            var at = victim.Ragdoll.Pelvis.position;
            float startDistance = HorizontalDistance(attacker.Ragdoll.Pelvis.position, at);
            bot.Script = new BotScript { Hunt = true, Target = new Vector2(at.x, at.z), StartDelay = bot.Elapsed };

            bool attackSeen = false, damagingSeen = false;
            float maxTip = 0f, minDistance = float.MaxValue;
            double began = Time.timeAsDouble;
            yield return RunUntil(() => landed, 15f, () =>
            {
                attackSeen |= attacker.SwordArm.State == SwordArmState.Attack;
                damagingSeen |= blade.CanDamage;
                maxTip = Mathf.Max(maxTip, blade.TipVelocity.magnitude);
                minDistance = Mathf.Min(minDistance, HorizontalDistance(attacker.Ragdoll.Pelvis.position, victim.Ragdoll.Pelvis.position));
            });
            double took = Time.timeAsDouble - began;
            bot.Script = new BotScript(); // let go and stand

            Debug.Log($"[TEST] coop blow, {what}: started {N(startDistance, "F2")} m away, came to {N(minDistance, "F2")} m; " +
                      $"attack state seen {attackSeen}, live blade seen {damagingSeen}, max tip speed {N(maxTip, "F1")} m/s; " +
                      $"{swordHits.Count} blow(s) after {N(took, "F2")} s" +
                      (swordHits.Count > 0 ? $": {swordHits[0].hit.Part}, base {N(swordHits[0].hit.Damage, "F1")}, final {N(swordHits[0].final, "F1")}, relative speed {N(swordHits[0].hit.Velocity.magnitude, "F1")} m/s" : "") +
                      $"; sword arm {attacker.SwordArm.State}, aim {attacker.SwordArm.Aim}, limp {attacker.Ragdoll.IsLimp}");
            Assert.IsTrue(attackSeen, what + ": the attacker's sword arm never went into Attack on the host");
            Assert.IsTrue(landed, what + $": no blow landed in 15 s{(swordHits.Count > 0 ? $" but {swordHits.Count} that do(es) not count" : "")}");
            Assert.AreSame(victim.Health, swordHits[0].target, what + ": the blade hit somebody else");
            Assert.AreEqual(attacker.Body, swordHits[0].hit.Attacker, what + ": the hit does not name its attacker");
            Assert.That(swordHits[0].final, Is.GreaterThan(0f));

            // The attack is let go; a second blow may still land in the meantime.
            yield return Run(1.5f);
            Assert.AreEqual(SwordArmState.Guard, attacker.SwordArm.State, what + ": the attack was not let go");

            // All of it was the blade's doing, and the client has the same numbers.
            float byBlade = 0f;
            int bladeBlows = 0;
            foreach (var blow in swordHits)
            {
                if (blow.target != victim.Health) continue;
                byBlade += blow.final;
                bladeBlows++;
            }
            Assert.AreEqual(bladeBlows, hostDamage.Count, what + ": the victim took damage that did not come from the blade");
            Assert.That(victim.Health.Current, Is.EqualTo(Mathf.Max(0f, before - byBlade)).Within(1e-3f), what + ": the victim's health on the host");
            Assert.That(victim.Health.Current, Is.LessThan(before));
            yield return WaitUntil(() => clientDamage.Count == hostDamage.Count && shownVictim.Health.Current == victim.Health.Current, 5f,
                $"{what}: the blow(s) to reach the client (host {hostDamage.Count} blow(s), health {victim.Health.Current}; client {clientDamage.Count}, {shownVictim.Health.Current})");
            for (int i = 0; i < hostDamage.Count; i++)
            {
                Assert.AreEqual(hostDamage[i].final, clientDamage[i].final, $"{what}: the damage of blow {i} on the client");
                Assert.AreEqual(hostDamage[i].hit.Part, clientDamage[i].hit.Part, $"{what}: the bone of blow {i} on the client");
                Assert.That(Vector3.Distance(hostDamage[i].hit.Point, clientDamage[i].hit.Point), Is.LessThan(1e-4f), $"{what}: where blow {i} landed, on the client");
            }
            Assert.AreEqual(victim.Health.IsDead, shownVictim.Health.IsDead);
            Debug.Log($"[TEST] coop blow, {what}: {hostDamage.Count} blow(s), health {N(before, "F1")} -> {N(victim.Health.Current, "F1")} on the host and {N(shownVictim.Health.Current, "F1")} on the client");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Coop_AClientsSwordBlow_MadeOfIntentsAlone_HurtsTheDummy_OnTheHostAndTheClient()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, client);
            var mine = client.Session.LocalPlayer;
            var body = On(host, mine);
            var dummy = DummyOf(host);
            dummy.Health.RespawnDelay = 100000f; // a dummy that got up again would be at full health

            // The host has nothing but packets to go by for this body.
            Assert.IsNull(body.Bot);
            Assert.IsNull(body.Controller);
            Assert.IsFalse(mine.Bot.ApplyLocally);
            int intentsBefore = body.IntentsReceived;
            var swingBefore = body.SwingReceived;

            // Not a touch from before the first cut: when the blade goes live in front of the dummy it may
            // brush it at 3 m/s, with no swing in it yet (2 times of 16). The blow this is about is a cut's.
            yield return LandABlow(host, client, body, mine.Bot, dummy, "the client's player on the dummy",
                counts: () => Vector2.Distance(swingBefore, body.SwingReceived) > 0.5f);

            Assert.That(body.IntentsReceived, Is.GreaterThan(intentsBefore + 30), "the blow was not made of intent packets");
            Assert.That(Vector2.Distance(swingBefore, body.SwingReceived), Is.GreaterThan(0.5f), "no swing arrived in the intent packets");
            Assert.That(Vector2.Distance(mine.SwingSent, body.SwingReceived), Is.LessThan(0.002f), "swing sent and swing received differ");
            Assert.AreEqual(100f, host.Session.LocalPlayer.Health.Current, "the host's player was hurt on the way");
            Assert.AreEqual(100f, body.Health.Current, "the attacker hurt itself");
            Assert.AreEqual(0, host.Session.IntentsRefused);
            LogErrorsSeen("coop blow by a client");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Coop_TheHostsOwnSwordBlow_HurtsTheDummy_OnTheHostAndTheClient()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, client);
            var hostPlayer = host.Session.LocalPlayer;
            var dummy = DummyOf(host);
            dummy.Health.RespawnDelay = 100000f;
            Assert.IsTrue(hostPlayer.Bot.ApplyLocally, "the host does not apply its own player's intent directly");

            yield return LandABlow(host, client, hostPlayer, hostPlayer.Bot, dummy, "the host's player on the dummy");

            Assert.AreEqual(0, hostPlayer.IntentsReceived, "the host's own player was driven by packets");
            Assert.AreEqual(100f, hostPlayer.Health.Current, "the attacker hurt itself");
            Assert.AreEqual(100f, PlayerOfSlot(host, 1).Health.Current, "the client's player was hurt on the way");
            LogErrorsSeen("coop blow by the host");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Coop_AClientsSwordBlow_HurtsAnotherPlayer_OnTheHostAndTheClient()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, client);
            var mine = client.Session.LocalPlayer;
            var body = On(host, mine);
            var hostPlayer = host.Session.LocalPlayer;

            // Its sword hangs at its side. Held in guard it is in the way, and every cut bounces off it, as
            // it should (see the Rebound tests); the bot makes the same two cuts over and over, so that
            // went on for the whole 15 s in 5 runs of 16. Who may hurt whom is what this is about.
            hostPlayer.SwordArm.enabled = false;

            yield return LandABlow(host, client, body, mine.Bot, hostPlayer, "the client's player on the host's player");

            Assert.AreEqual(100f, body.Health.Current, "the attacker hurt itself");
            Assert.AreEqual(100f, DummyOf(host).Health.Current, "the dummy was hurt");
            LogErrorsSeen("coop blow on a player");
        }

        /// <summary>
        /// The Committed combat mode in co-op: what the client holds (the thrust modifier, the
        /// double-click) reaches the host's body through intent packets, the swing is the host's,
        /// and both of the victim's health pools are the same on both sides.
        /// </summary>
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Coop_Committed_AClientsThrustAndHeavySwing_AreMadeByTheHost_AndBothPoolsReachTheClient()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, client);
            var mine = client.Session.LocalPlayer;
            var body = On(host, mine);
            var dummy = DummyOf(host);
            var shown = On(client, dummy);
            dummy.Health.MaxHealth = 1000f;
            Assert.IsNull(body.Bot, "the host has nothing but packets to go by");
            foreach (var kind in new[] { SwingKind.Thrust, SwingKind.Heavy })
            {
                int hits = 0;
                var kinds = new HashSet<SwingKind>();
                System.Action<HitInfo, Health, float> onHit = (hit, target, final) => { if (target == dummy.Health) hits++; };
                body.SwordArm.Sword.Hit += onHit;
                var at = dummy.Ragdoll.Pelvis.position;
                mine.Bot.Script = new BotScript
                {
                    Hunt = true, Target = new Vector2(at.x, at.z), Reach = 1.35f, StartDelay = mine.Bot.Elapsed,
                    Thrust = kind == SwingKind.Thrust, Heavy = kind == SwingKind.Heavy,
                };
                yield return RunUntil(() => hits > 0 && kinds.Contains(kind), 20f, () => { if (body.SwordArm.IsSwinging) kinds.Add(body.SwordArm.Swing.Kind); });
                mine.Bot.Script = new BotScript();
                body.SwordArm.Sword.Hit -= onHit;
                Debug.Log($"[TEST] coop committed, {kind}: {hits} hit(s), swings seen on the host: {string.Join(", ", kinds)}; dummy {N(dummy.Health.Wounds, "F1")} / {N(dummy.Health.Daze, "F1")}");
                Assert.IsTrue(kinds.Contains(kind), $"the client held {kind}; the host's arm made {string.Join(", ", kinds)}");
                Assert.That(hits, Is.GreaterThan(0), $"{kind}: no blow landed in 20 s");
                Assert.IsFalse(mine.SwordArm.IsSwinging, "the client's own copy of the arm swings");
                yield return Run(1.5f);
                Assert.AreEqual(SwordArmState.Guard, body.SwordArm.State, "the attack was not let go");
            }
            Assert.That(dummy.Health.Wounds, Is.LessThan(1000f));
            Assert.That(dummy.Health.Daze, Is.LessThan(1000f));
            yield return WaitUntil(() => shown.Health.Wounds == dummy.Health.Wounds && shown.Health.Daze == dummy.Health.Daze, 5f, "both pools to reach the client");
            Assert.IsTrue(shown.Health.HasTwoPools);
            Assert.AreEqual(dummy.Health.Current, shown.Health.Current);
            LogErrorsSeen("coop committed swings");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Coop_Committed_TheHostsSkeleton_KillsAClientsIdlePlayer_TheSameBlowsOnBothSides()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            SetSkeletons(host, 1);
            yield return Run(0.5f);
            yield return StartHost(host);
            yield return Join(host, client);
            yield return null;
            var skeleton = SkeletonOf(host);
            var mine = client.Session.LocalPlayer;
            var body = On(host, mine);
            var onHost = new List<float>();
            var onClient = new List<float>();
            body.Health.Damaged += (hit, final) => onHost.Add(final);
            mine.Health.Damaged += (hit, final) => onClient.Add(final);
            int byBlade = 0, clientDeaths = 0;
            skeleton.SwordArm.Sword.Hit += (hit, target, final) => { if (target == body.Health) byBlade++; };
            mine.Health.Died += () => clientDeaths++;
            yield return WalkPlayerTo(mine, body, new Vector3(1.5f, 0f, 5.5f), 0.5f, 15f);
            double began = Time.timeAsDouble;
            yield return RunUntil(() => body.Health.IsDead, 90f);
            Debug.Log($"[TEST] coop committed, the skeleton against the client's idle player: dead {body.Health.IsDead} after {N(Time.timeAsDouble - began)} s, {onHost.Count} blow(s), parries {body.SwordArm.Parries}");
            Assert.IsTrue(body.Health.IsDead, "standing idle, parrying by itself, the player should wear down in the end");
            yield return WaitUntil(() => clientDeaths == 1 && onClient.Count == onHost.Count, 5f, "the death and the blows to reach the client");
            CollectionAssert.AreEqual(onHost, onClient);
            Assert.AreEqual(byBlade, onHost.Count, "damage that was not the skeleton's blade");
            LogErrorsSeen("coop committed skeleton");
        }

        // ------------------------------------------------------------------ who may announce a hit

        const BindingFlags AnyMember = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>
        /// What a client with altered code could do: put NetCharacter's RPCs ("a hit landed", "a blade
        /// was stopped") on the wire without the check the generated method makes before sending. Uses Netcode's own
        /// send path (the one the generated method calls), claiming the permission the RPC had
        /// before it was restricted to the host.
        /// </summary>
        static void ForgeRpcs(NetCharacter onClient, byte part, Vector3 point, float damage)
        {
            // Their ids are the keys of the type's table of RPC handlers. Which is whose it does not say:
            // each gets both messages, so each gets its own.
            var table = typeof(NetworkBehaviour).GetField("__rpc_func_table", AnyMember);
            Assert.IsNotNull(table, "Netcode's __rpc_func_table is gone");
            var ofCharacter = (IDictionary)((IDictionary)table.GetValue(null))[typeof(NetCharacter)];
            Assert.IsNotNull(ofCharacter, "NetCharacter has no RPC table");
            // Four: a hit, a clash, (protocol 14) an enemy's cue and (protocol 15) a card's effect. Each gets the bytes below: all are forged.
            Assert.AreEqual(4, ofCharacter.Count, "NetCharacter no longer has exactly four RPCs: forge the new one too");
            var begin = typeof(NetworkBehaviour).GetMethod("__beginSendRpc", AnyMember);
            var end = typeof(NetworkBehaviour).GetMethod("__endSendRpc", AnyMember);
            Assert.IsNotNull(begin, "Netcode's __beginSendRpc is gone");
            Assert.IsNotNull(end, "Netcode's __endSendRpc is gone");
            var claimed = new RpcAttribute.RpcAttributeParams { Delivery = RpcDelivery.Reliable, InvokePermission = RpcInvokePermission.Everyone };
            foreach (var key in ofCharacter.Keys)
                foreach (bool hit in new[] { true, false })
                {
                    uint id = (uint)key;
                    var writer = (FastBufferWriter)begin.Invoke(onClient, new object[] { id, default(RpcParams), claimed, SendTo.NotServer, RpcDelivery.Reliable });
                    if (hit) writer.WriteValueSafe(part);
                    writer.WriteValueSafe(point);
                    if (hit) writer.WriteValueSafe(damage);
                    writer.WriteValueSafe(hit ? (byte)DamageType.Cutting : (byte)90); // (or the speed of a clash)
                    writer.WriteValueSafe(hit ? (byte)255 : (byte)0);                  // who struck (or the flags of a clash)
                    end.Invoke(onClient, new object[] { writer, id, default(RpcParams), claimed, SendTo.NotServer, RpcDelivery.Reliable });
                }
        }

        [UnityTest]
        public IEnumerator Coop_OnlyTheHostAnnouncesHits_AClientsAttemptReachesNobody()
        {
            LogAssert.ignoreFailingMessages = true; // Netcode may log the refusal
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var cheat = MakePeer("Client A", ownPhysics: true, bot: new BotScript());
            var other = MakePeer("Client B", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, cheat);
            yield return Join(host, other);
            yield return Run(0.3f);

            var dummy = DummyOf(host);
            var onCheat = On(cheat, dummy);
            var onOther = On(other, dummy);
            var seenByOther = new List<(HitInfo hit, float final)>();
            var seenByCheat = new List<(HitInfo hit, float final)>();
            var seenByHost = new List<(HitInfo hit, float final)>();
            onOther.Health.Damaged += (hit, final) => seenByOther.Add((hit, final));
            onCheat.Health.Damaged += (hit, final) => seenByCheat.Add((hit, final));
            dummy.Health.Damaged += (hit, final) => seenByHost.Add((hit, final));

            var player = host.Session.LocalPlayer;
            int perksBefore = onOther.PerksTold + On(other, player).PerksTold;
            int clashesSeen = 0;
            On(other, player).SwordArm.Sword.Clashed += _ => clashesSeen++;
            player.SwordArm.Sword.Clashed += _ => clashesSeen++;

            // A client whose code has been altered to send it all the same: the host must not pass it on.
            ForgeRpcs(onCheat, (byte)BodyPartId.Head, new Vector3(1f, 2f, 3f), 777f);
            ForgeRpcs(On(cheat, player), (byte)BodyPartId.Chest, Vector3.zero, 555f);
            yield return Run(1f);
            Debug.Log($"[TEST] coop forged hit: the other client saw {seenByOther.Count} damage event(s)" +
                      (seenByOther.Count > 0 ? $" (part {seenByOther[0].hit.Part}, damage {N(seenByOther[0].final, "F1")})" : "") +
                      $", the host {seenByHost.Count}, the sender {seenByCheat.Count}; {_errors.Count} error log(s): {string.Join(" | ", _errors)}");
            Assert.AreEqual(0, seenByOther.Count, "a hit made up by one client was shown to another");
            Assert.AreEqual(0, seenByHost.Count, "a hit made up by a client reached the host's dummy");
            Assert.AreEqual(0, clashesSeen, "a clash made up by a client was shown to somebody");
            Assert.AreEqual(perksBefore, onOther.PerksTold + On(other, player).PerksTold, "a card effect made up by a client was shown to another");
            Assert.AreEqual(100f, dummy.Health.Current);
            Assert.AreEqual(100f, onOther.Health.Current);
            Assert.AreEqual(100f, host.Session.LocalPlayer.Health.Current);

            // The game's own client code does not get that far: Netcode refuses to send it at all.
            var method = typeof(NetCharacter).GetMethod("DamagedRpc", AnyMember);
            Assert.IsNotNull(method, "NetCharacter.DamagedRpc is gone");
            var refused = Assert.Throws<TargetInvocationException>(
                () => method.Invoke(onCheat, new object[] { (byte)BodyPartId.Head, new Vector3(1f, 2f, 3f), 777f, (byte)DamageType.Cutting, (byte)255 }),
                "a client may call the host's RPC");
            Assert.IsInstanceOf<RpcException>(refused.InnerException, "refused, but not by Netcode's permission check: " + refused.InnerException);
            method = typeof(NetCharacter).GetMethod("ClashedRpc", AnyMember);
            Assert.IsNotNull(method, "NetCharacter.ClashedRpc is gone");
            refused = Assert.Throws<TargetInvocationException>(() => method.Invoke(On(cheat, player), new object[] { Vector3.up, (byte)90, (byte)0 }), "a client may call the host's RPC");
            Assert.IsInstanceOf<RpcException>(refused.InnerException, "refused, but not by Netcode's permission check: " + refused.InnerException);

            // Nobody was thrown out, and the host's own announcements still arrive, once each.
            Assert.AreEqual(NetSessionState.Hosting, host.Net.State);
            Assert.AreEqual(NetSessionState.Connected, cheat.Net.State, "the sender lost its session");
            Assert.AreEqual(NetSessionState.Connected, other.Net.State, "the other client lost its session");
            Assert.AreEqual(4, host.Session.Characters.Count);
            var blow = new HitInfo { Part = BodyPartId.Chest, Point = dummy.Ragdoll.Pelvis.position, Damage = 25f };
            float dealt = dummy.Health.ApplyHit(in blow);
            yield return WaitUntil(() => seenByOther.Count > 0 && seenByCheat.Count > 0 && onOther.Health.Current == dummy.Health.Current, 5f, "the host's own hit to reach both clients");
            yield return Run(0.3f);
            Assert.AreEqual(1, seenByOther.Count);
            Assert.AreEqual(1, seenByCheat.Count);
            Assert.AreEqual(dealt, seenByOther[0].final);
            Assert.AreEqual(BodyPartId.Chest, seenByOther[0].hit.Part);
            Assert.AreEqual(100f - dealt, onOther.Health.Current);
            player.SwordArm.Sword.NotifyReplicaClash(new ClashInfo { Point = Vector3.up, Speed = 9f });
            yield return WaitUntil(() => clashesSeen >= 2, 5f, "the host's own clash to reach the other client");
        }

        // ------------------------------------------------------------------ dying and getting up

        [UnityTest]
        public IEnumerator Coop_APlayerKilledOnline_GetsUpWhereItFell_AndItsOwnerWalksItOn()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            // The client's owner keeps the walk key down the whole time.
            var client = MakePeer("Client", ownPhysics: true,
                bot: new BotScript { Direction = new Vector2(-1f, 0f), StartDelay = 0.2f, WalkSeconds = 1000f });
            yield return StartHost(host);
            yield return Join(host, client);
            var mine = client.Session.LocalPlayer;
            var body = On(host, mine);
            var hostPlayer = host.Session.LocalPlayer;
            var shownHostPlayer = On(client, hostPlayer);

            Assert.AreEqual(5f, SandboxNetwork.PlayerRespawnDelay);
            Assert.AreEqual(SandboxNetwork.PlayerRespawnDelay, body.Health.RespawnDelay, "the client's player has no respawn delay on the host");
            Assert.AreEqual(SandboxNetwork.PlayerRespawnDelay, hostPlayer.Health.RespawnDelay, "the host's player has no respawn delay");
            Assert.AreEqual(SandboxNetwork.DummyRespawnDelay, DummyOf(host).Health.RespawnDelay);

            yield return Run(1.2f);
            Assert.That(body.Ragdoll.HorizontalVelocity.magnitude, Is.GreaterThan(1.5f), "the client's body is not walking before it is killed");

            int died = 0, revived = 0, hostDied = 0, hostRevived = 0;
            mine.Health.Died += () => died++;
            mine.Health.Revived += () => revived++;
            shownHostPlayer.Health.Died += () => hostDied++;
            shownHostPlayer.Health.Revived += () => hostRevived++;

            // Killed on the host, both of them (as a friend's sword does; here without the sword).
            var kill = new HitInfo { Part = BodyPartId.Head, Point = body.Ragdoll.Pelvis.position, Damage = 1000f };
            body.Health.ApplyHit(in kill);
            hostPlayer.Health.ApplyHit(in kill);
            double killedAt = Time.timeAsDouble;
            Assert.IsTrue(body.Health.IsDead);
            Assert.IsTrue(hostPlayer.Health.IsDead);
            yield return WaitUntil(() => mine.Health.IsDead && shownHostPlayer.Health.IsDead, 5f, "the deaths to reach the client");
            Assert.AreEqual(0f, mine.Health.Current);

            yield return Run(2.5f);
            var fell = body.Ragdoll.Pelvis.position;
            Assert.IsTrue(body.Health.IsDead, "the client's player got up early");
            Assert.IsTrue(body.Ragdoll.IsLimp);
            Assert.IsTrue(mine.Ragdoll.IsLimp, "the dead player is not limp on its owner's screen");
            Assert.That(fell.y, Is.LessThan(0.6f), "the dead player did not fall");
            Assert.IsTrue(body.IntentLive, "the owner's packets stopped while its player was dead");
            yield return Run(1.5f);
            Assert.That(HorizontalDistance(fell, body.Ragdoll.Pelvis.position), Is.LessThan(0.3f), "a dead player walks");

            yield return RunUntil(() => !body.Health.IsDead && !hostPlayer.Health.IsDead, 5f);
            double downFor = Time.timeAsDouble - killedAt;
            var roseAt = body.Ragdoll.Pelvis.position;
            Assert.IsFalse(body.Health.IsDead, $"the client's player is still dead {N(downFor, "F1")} s after it was killed");
            Assert.IsFalse(hostPlayer.Health.IsDead, "the host's player is still dead");
            Assert.That(downFor, Is.EqualTo(SandboxNetwork.PlayerRespawnDelay).Within(0.25), "how long the player was down");
            Assert.That(HorizontalDistance(fell, roseAt), Is.LessThan(0.3f), "the player did not get up where it fell");
            Assert.AreEqual(100f, body.Health.Current);
            yield return WaitUntil(() => !mine.Health.IsDead && mine.Health.Current == 100f && !shownHostPlayer.Health.IsDead, 5f, "the revivals to reach the client");
            Assert.AreEqual(1, died);
            Assert.AreEqual(1, revived);
            Assert.AreEqual(1, hostDied);
            Assert.AreEqual(1, hostRevived);

            // On its feet again, and going where its owner sends it.
            yield return Run(3.5f);
            var end = body.Ragdoll.Pelvis.position;
            Debug.Log($"[TEST] coop player revival: down for {N(downFor, "F2")} s, fell at {fell}, rose at {roseAt}, 3.5 s later at {end} " +
                      $"(height {N(end.y)}, speed {N(body.Ragdoll.HorizontalVelocity.magnitude, "F2")} m/s); the client saw {died} death(s), {revived} revival(s); " +
                      $"the host's player stands at height {N(hostPlayer.Ragdoll.Pelvis.position.y)}");
            Assert.IsFalse(body.Ragdoll.IsLimp);
            Assert.IsFalse(mine.Ragdoll.IsLimp, "the revived player is still limp on its owner's screen");
            Assert.That(roseAt.x - end.x, Is.GreaterThan(2f), "the revived player does not walk where its owner sends it");
            Assert.That(end.y, Is.EqualTo(body.Ragdoll.StandHeight).Within(0.08f), "the revived player is not on its feet");
            Assert.That(body.Ragdoll.HorizontalVelocity.magnitude, Is.GreaterThan(1.5f));
            Assert.That(hostPlayer.Ragdoll.Pelvis.position.y, Is.EqualTo(hostPlayer.Ragdoll.StandHeight).Within(0.08f), "the host's revived player is not on its feet");
            Assert.That(Vector3.Distance(end, mine.Ragdoll.Pelvis.transform.position), Is.LessThan(0.6f), "the owner does not see its revived player where it is");
            LogErrorsSeen("coop player revival");
        }

        // ------------------------------------------------------------------ the swing at the release

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Coop_SwingThatArrivesWithTheReleaseOfAttack_IsAppliedBeforeTheHostLetsGo()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, client);
            var mine = client.Session.LocalPlayer;
            var body = On(host, mine);
            var arm = body.SwordArm;

            // The host has heard from the client (the first packet a host ever gets from a client
            // is taken whole, whatever its swing count; every later one by what it adds).
            yield return WaitUntil(() => body.IntentsReceived > 0, 5f, "the client's first intent packet to reach the host");
            // The client's own packets stop; from here on the test writes them.
            mine.enabled = false;
            yield return Run(NetProtocol.IntentTimeout + 0.2f);
            Assert.IsFalse(body.IntentLive);
            // Four frames to a physics step, so that "after the next physics step" and "in the next frame" differ.
            Time.captureDeltaTime = 1f / 240f;

            ushort seq = (ushort)(mine.IntentsSent + 100);
            byte held = (byte)(NetProtocol.IntentAttack | NetProtocol.IntentHasAim);
            byte released = NetProtocol.IntentHasAim;
            var facing = body.Ragdoll.FacingDirection;
            var aim = body.Ragdoll.Pelvis.position + new Vector3(facing.x, 0f, facing.z).normalized * 5f;
            aim.y = 0f;
            int swingTotal = 12345; // wherever the owner's count happens to be

            // Attack held, no swing, until the arm is in the attack pose.
            double limit = Time.timeAsDouble + 2.0;
            while (!(arm.State == SwordArmState.Attack && arm.Sword.CanDamage) && Time.timeAsDouble < limit)
            {
                Feed(body, ++seq, held, 0, 0, aim, swingTotal, 0);
                yield return null;
            }
            Assert.AreEqual(SwordArmState.Attack, arm.State, "the forged attack did not reach the sword arm");
            Assert.AreEqual(Vector2.zero, body.Driver.LastIntent.SwingDelta);
            // Start right after a physics step, so that the next one is four frames away.
            double fixedBefore = Time.fixedTimeAsDouble;
            while (Time.fixedTimeAsDouble == fixedBefore)
            {
                Feed(body, ++seq, held, 0, 0, aim, swingTotal, 0);
                yield return null;
            }
            var targetBefore = arm.AimTarget;
            var receivedBefore = body.SwingReceived;

            // The packet of the release: Attack is no longer held, and the swing count is half an
            // aim unit further, made in the frames (or the lost packets) before the button came up.
            const float swing = 0.5f;
            swingTotal += Mathf.RoundToInt(swing * NetProtocol.SwingUnitsPerAim);
            Feed(body, ++seq, released, 0, 0, aim, swingTotal, 0);
            Assert.IsFalse(body.LastReceivedIntent.Attack);

            var log = new System.Text.StringBuilder();
            int framesHeld = 0, framesHeldWithoutSwing = 0, stepsWhileHeld = 0, frames = 0;
            bool swingSubmittedUnderAttack = false, releasedSeen = false, heldAfterRelease = false;
            var targetAtRelease = Vector2.zero;
            double lastFixed = Time.fixedTimeAsDouble;
            for (int i = 0; i < 40; i++)
            {
                yield return null;
                frames++;
                var applied = body.Driver.LastIntent;
                bool stepped = Time.fixedTimeAsDouble != lastFixed;
                lastFixed = Time.fixedTimeAsDouble;
                log.Append($" [{i}: attack {(applied.Attack ? 1 : 0)} swing {N(applied.SwingDelta.x, "F2")} step {(stepped ? 1 : 0)} {arm.State} target {N(arm.AimTarget.x, "F2")}]");
                if (applied.Attack)
                {
                    if (releasedSeen) heldAfterRelease = true;
                    framesHeld++;
                    if (stepped && framesHeld > 1) stepsWhileHeld++;
                    if (applied.SwingDelta != Vector2.zero) swingSubmittedUnderAttack |= Mathf.Abs(applied.SwingDelta.x - swing) < 1e-3f;
                    else framesHeldWithoutSwing++;
                }
                else if (!releasedSeen)
                {
                    releasedSeen = true;
                    targetAtRelease = arm.AimTarget;
                }
                Feed(body, ++seq, released, 0, 0, aim, swingTotal, 0); // the owner goes on saying: released, nothing new
            }
            Debug.Log($"[TEST] coop swing at release: the host held Attack for {framesHeld} frame(s) after the release packet ({framesHeldWithoutSwing} of them waiting for the physics step), " +
                      $"aim target {targetBefore} -> {targetAtRelease}; swing received {N(body.SwingReceived.x - receivedBefore.x, "F3")};{log}");

            Assert.IsTrue(swingSubmittedUnderAttack, "the swing that came with the release was not handed to the sword arm under Attack");
            Assert.That(targetAtRelease.x - targetBefore.x, Is.EqualTo(swing).Within(1e-3f), "the sword arm's aim did not move by the swing before the attack was let go");
            Assert.That(targetAtRelease.y, Is.EqualTo(targetBefore.y).Within(1e-3f));
            Assert.That(framesHeldWithoutSwing, Is.GreaterThan(0), "Attack was not held until a physics step had taken the swing (with four frames to a step it has to wait)");
            Assert.That(framesHeld, Is.LessThanOrEqualTo(6), "Attack was held on for longer than one physics step");
            Assert.IsTrue(releasedSeen, "the host never let go of Attack");
            Assert.IsFalse(heldAfterRelease, "Attack came back after it was let go");
            Assert.That(body.SwingReceived.x - receivedBefore.x, Is.EqualTo(swing).Within(1e-3f));
            yield return Run(0.5f, () => Feed(body, ++seq, released, 0, 0, aim, swingTotal, 0));
            Assert.AreEqual(SwordArmState.Guard, arm.State, "the sword arm did not go back to guard");

            // With Block held as Attack comes up, Block wins as it does offline: the swing is not
            // turned into an attack.
            byte blocking = (byte)(NetProtocol.IntentBlock | NetProtocol.IntentHasAim);
            swingTotal += Mathf.RoundToInt(swing * NetProtocol.SwingUnitsPerAim);
            Feed(body, ++seq, blocking, 0, 0, aim, swingTotal, 0);
            bool attackStateSeen = false;
            yield return Run(0.5f, () =>
            {
                attackStateSeen |= arm.State == SwordArmState.Attack;
                Assert.IsTrue(body.Driver.LastIntent.Block, "Block was dropped");
                Feed(body, ++seq, blocking, 0, 0, aim, swingTotal, 0);
            });
            Assert.IsFalse(attackStateSeen, "a swing that came with Block held made the arm attack");
            Assert.AreEqual(SwordArmState.Block, arm.State);

            // Swing made during a silence is still not replayed, release or not.
            yield return Run(NetProtocol.IntentTimeout + 0.2f);
            Assert.IsFalse(body.IntentLive);
            swingTotal += Mathf.RoundToInt(2f * NetProtocol.SwingUnitsPerAim);
            Feed(body, ++seq, released, 0, 0, aim, swingTotal, 0);
            yield return null;
            Assert.IsFalse(body.Driver.LastIntent.Attack, "swing from before a silence was turned into an attack");
            Assert.AreEqual(Vector2.zero, body.Driver.LastIntent.SwingDelta);
            LogErrorsSeen("coop swing at release");
        }
    }
}
