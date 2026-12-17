using System.Collections.Generic;
using Phazeless.Combat;
using Phazeless.Dungeon;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Phazeless.Net
{
    /// <summary>
    /// The rewards between rooms (<see cref="RunRewards"/>) in a session; the messages are described
    /// in <see cref="NetProtocol"/>. The host's RunRewards is the only one that decides: it makes the
    /// offers when a room is cleared, checks every choice and applies it. Each client is sent its own
    /// rewards, whole, whenever they change (phz.reward: its upgrades, what it was healed and given,
    /// and its offers on the present floor), and asks for a card with phz.choose, which names the
    /// room and the card's place in the offer and nothing else: whose choice it is, is the sender's.
    /// </summary>
    public sealed class NetRewards
    {
        const int ChooseBytes = 6;
        const int MaxOffers = 16, MaxGear = 32, MaxUpgrades = 32;

        readonly DungeonNetwork _net;
        readonly Dictionary<ulong, int> _slotOf = new Dictionary<ulong, int>();
        readonly HashSet<ulong> _forgers = new HashSet<ulong>();
        uint _seq, _lastSeq;
        bool _anyApplied;

        // For logs and tests.
        public int Sent { get; private set; }
        public int Applied { get; private set; }
        public int ChoicesSent { get; private set; }
        public int ChoicesReceived { get; private set; }
        public int ChoicesRefused { get; private set; }
        public RewardRefusal LastRefusal { get; private set; }
        public int Malformed { get; private set; }
        /// <summary>Host: phz.reward messages that came from a client (only the host may send one): thrown away.</summary>
        public int Forged { get; private set; }

        public NetRewards(DungeonNetwork net) => _net = net;

        RunRewards Rewards => _net.Bootstrap != null ? _net.Bootstrap.Rewards : null;
        bool Hosting => _net.Session != null && _net.Session.IsHost;

        internal void Begin(NetSession session)
        {
            var messaging = session.Manager.CustomMessagingManager;
            _slotOf.Clear();
            _forgers.Clear();
            _anyApplied = false;
            _lastSeq = 0;
            var rewards = Rewards;
            if (session.IsHost)
            {
                messaging.RegisterNamedMessageHandler(NetProtocol.ChooseMessage, OnChoose);
                messaging.RegisterNamedMessageHandler(NetProtocol.RewardMessage, OnForged);
                if (rewards != null)
                {
                    rewards.Changed -= OnChanged;
                    rewards.Changed += OnChanged;
                }
            }
            else
            {
                messaging.RegisterNamedMessageHandler(NetProtocol.RewardMessage, OnReward);
                if (rewards != null) rewards.SendChoice = Ask;
            }
            _started = false;
        }

        bool _started;

        /// <summary>The session is on (a client is in the host's game): a client plays the host's run, and what it had of its own goes.</summary>
        internal void Started(NetSession session)
        {
            _started = true;
            if (!session.IsHost) Rewards?.Restart();
        }

        internal void End(int mySlot)
        {
            var rewards = Rewards;
            if (rewards != null)
            {
                rewards.Changed -= OnChanged;
                rewards.SendChoice = null;
                if (_net.Bootstrap != null) rewards.RewardsOn = _net.Bootstrap.RewardsOn; // this peer's own again
                // Alone again: this peer's own rewards go on as the offline player's. (A join that
                // never got in touched nothing.)
                if (_started) rewards.KeepOnly(mySlot);
            }
            _slotOf.Clear();
            _started = false;
        }

        // ------------------------------------------------------------------ host

        /// <summary>Host: a player character spawned: its slot, and its upgrades on its body.</summary>
        internal void OnPlayerSpawned(NetCharacter character)
        {
            if (!Hosting || character.Body == null) return;
            _slotOf[character.OwnerClientId] = character.Info.Slot;
            Rewards?.ApplyTo(character.Body, character.Info.Slot);
        }

        /// <summary>Host: a client has left. Whoever takes its slot later begins with nothing.</summary>
        internal void OnClientLeft(ulong clientId)
        {
            if (!_slotOf.TryGetValue(clientId, out int slot)) return;
            _slotOf.Remove(clientId);
            Rewards?.ForgetSlot(slot);
        }

        void OnChanged(int slot)
        {
            if (!Hosting) return;
            foreach (var pair in _slotOf)
                if (pair.Value == slot && pair.Key != _net.Session.Manager.LocalClientId) Send(pair.Key);
        }

        /// <summary>Host: a client's rewards, whole, to it (when it joins, has built a floor, or they change).</summary>
        internal void Send(ulong clientId)
        {
            var session = _net.Session;
            var rewards = Rewards;
            if (!Hosting || rewards == null || session.Manager == null || clientId == session.Manager.LocalClientId) return;
            int slot = _slotOf.TryGetValue(clientId, out int s) ? s : -1;
            var character = session.PlayerOf(clientId);
            if (slot < 0 && character != null) slot = _slotOf[clientId] = character.Info.Slot;
            if (slot < 0) return;
            var mine = rewards.Of(slot);
            _seq++;
            using (var writer = new FastBufferWriter(1024, Allocator.Temp))
            {
                writer.WriteValueSafe(_seq);
                writer.WriteValueSafe(_net.Epoch);
                writer.WriteValueSafe((byte)slot);
                writer.WriteValueSafe((byte)(rewards.RewardsOn ? 1 : 0));
                var taken = new List<(UpgradeSpec Spec, int Count)>(mine.Have.Taken());
                int n = Mathf.Min(taken.Count, MaxUpgrades);
                writer.WriteValueSafe((byte)n);
                for (int i = 0; i < n; i++)
                {
                    writer.WriteValueSafe((byte)taken[i].Spec.Id);
                    writer.WriteValueSafe((byte)Mathf.Clamp(taken[i].Count, 0, 255));
                }
                writer.WriteValueSafe((byte)Mathf.Clamp(mine.Heals, 0, 255));
                int g = Mathf.Min(mine.Gear.Count, MaxGear);
                writer.WriteValueSafe((byte)g);
                for (int i = mine.Gear.Count - g; i < mine.Gear.Count; i++) writer.WriteValueSafe((byte)mine.Gear[i]);
                int m = Mathf.Min(mine.Offers.Count, MaxOffers);
                writer.WriteValueSafe((byte)m);
                for (int i = 0; i < m; i++)
                {
                    var o = mine.Offers[i];
                    writer.WriteValueSafe((byte)o.Room);
                    writer.WriteValueSafe((byte)(o.Taken < 0 ? 255 : o.Taken));
                    writer.WriteValueSafe((byte)(o.Pending ? 1 : 0));
                    int c = Mathf.Min(o.Cards.Count, RewardDefaults.CardsPerOffer);
                    writer.WriteValueSafe((byte)c);
                    for (int k = 0; k < c; k++)
                    {
                        writer.WriteValueSafe((byte)o.Cards[k].Kind);
                        writer.WriteValueSafe(o.Cards[k].Value);
                    }
                }
                session.Manager.CustomMessagingManager.SendNamedMessage(NetProtocol.RewardMessage, clientId, writer, NetworkDelivery.ReliableSequenced);
                Sent++;
            }
        }

        void OnChoose(ulong sender, FastBufferReader reader)
        {
            var session = _net.Session;
            var rewards = Rewards;
            if (!Hosting || sender == session.Manager.LocalClientId) return;
            if (reader.Length - reader.Position != ChooseBytes) { Malformed++; return; }
            reader.ReadValueSafe(out uint epoch);
            reader.ReadValueSafe(out byte room);
            reader.ReadValueSafe(out byte card);
            ChoicesReceived++;
            var character = session.PlayerOf(sender);
            RewardRefusal why;
            if (rewards == null) why = RewardRefusal.Off;
            else if (epoch != _net.Epoch) why = RewardRefusal.NoOffer; // about a floor that is no more
            else if (character == null || !character.IsSpawned || character.Health == null) why = RewardRefusal.Down;
            else why = rewards.Choose(character.Info.Slot, room, card, character.Health, RewardDefaults.RemoteSlack);
            if (why == RewardRefusal.None) return;
            ChoicesRefused++;
            LastRefusal = why;
            // The client's cards may show what it is no longer offered: it is told again how things stand.
            Send(sender);
        }

        void OnForged(ulong sender, FastBufferReader reader)
        {
            Forged++;
            if (_forgers.Add(sender)) Log($"dropped a reward message from client id={sender} (and will drop any more, unlogged)");
        }

        // ------------------------------------------------------------------ client

        /// <summary>This peer's player asks the host for card <paramref name="card"/> of its offer in <paramref name="room"/>.</summary>
        internal void Ask(int room, int card)
        {
            var session = _net.Session;
            if (session == null || session.IsHost || session.Manager == null || !session.Manager.IsListening) return;
            using (var writer = new FastBufferWriter(ChooseBytes, Allocator.Temp))
            {
                writer.WriteValueSafe(_net.BuiltEpoch);
                writer.WriteValueSafe((byte)Mathf.Clamp(room, 0, 255));
                writer.WriteValueSafe((byte)Mathf.Clamp(card, 0, 255));
                session.Manager.CustomMessagingManager.SendNamedMessage(NetProtocol.ChooseMessage, NetworkManager.ServerClientId, writer, NetworkDelivery.Reliable);
            }
            ChoicesSent++;
            Log($"asks for reward room={room} card={card}");
        }

        /// <summary>For tests: a choice as a forger would make it (any epoch, room, card; or a message of the wrong size).</summary>
        internal void SendRawForTests(uint epoch, byte room, byte card, bool wrongSize = false)
        {
            var session = _net.Session;
            using (var writer = new FastBufferWriter(ChooseBytes + 1, Allocator.Temp))
            {
                writer.WriteValueSafe(epoch);
                writer.WriteValueSafe(room);
                writer.WriteValueSafe(card);
                if (wrongSize) writer.WriteValueSafe((byte)0);
                session.Manager.CustomMessagingManager.SendNamedMessage(NetProtocol.ChooseMessage, NetworkManager.ServerClientId, writer, NetworkDelivery.Reliable);
            }
        }

        /// <summary>For tests: a client pretends to be the host and sends a reward message.</summary>
        internal void ForgeForTests()
        {
            var session = _net.Session;
            using (var writer = new FastBufferWriter(16, Allocator.Temp))
            {
                writer.WriteValueSafe(1u);
                session.Manager.CustomMessagingManager.SendNamedMessage(NetProtocol.RewardMessage, NetworkManager.ServerClientId, writer, NetworkDelivery.Reliable);
            }
        }

        readonly RunRewards.PlayerRewards _told = new RunRewards.PlayerRewards();

        void OnReward(ulong sender, FastBufferReader reader)
        {
            var session = _net.Session;
            var rewards = Rewards;
            if (session == null || session.IsHost || sender != NetworkManager.ServerClientId || rewards == null) return;
            int toldSlot;
            bool toldOn;
            try
            {
                reader.ReadValueSafe(out uint seq);
                reader.ReadValueSafe(out uint epoch);
                reader.ReadValueSafe(out byte slot);
                if (slot >= RunRecord.Slots) { Malformed++; return; }
                toldSlot = slot;
                reader.ReadValueSafe(out byte on);
                toldOn = on != 0;
                _told.Clear();
                reader.ReadValueSafe(out byte n);
                if (n > MaxUpgrades) { Malformed++; return; }
                for (int i = 0; i < n; i++)
                {
                    reader.ReadValueSafe(out byte id);
                    reader.ReadValueSafe(out byte count);
                    if (Upgrades.Of((UpgradeId)id) != null) _told.Have.Set((UpgradeId)id, count);
                }
                reader.ReadValueSafe(out byte heals);
                _told.Heals = heals;
                reader.ReadValueSafe(out byte g);
                if (g > MaxGear) { Malformed++; return; }
                for (int i = 0; i < g; i++)
                {
                    reader.ReadValueSafe(out byte item);
                    if (Loadouts.IsKnownItem(item)) _told.Gear.Add((ItemKind)item);
                }
                reader.ReadValueSafe(out byte m);
                if (m > MaxOffers) { Malformed++; return; }
                for (int i = 0; i < m; i++)
                {
                    reader.ReadValueSafe(out byte room);
                    reader.ReadValueSafe(out byte taken);
                    reader.ReadValueSafe(out byte pending);
                    reader.ReadValueSafe(out byte c);
                    if (c > RewardDefaults.CardsPerOffer) { Malformed++; return; }
                    var offer = new RunRewards.Offer { Room = room, Taken = taken == 255 ? -1 : taken, Pending = pending != 0 };
                    for (int k = 0; k < c; k++)
                    {
                        reader.ReadValueSafe(out byte kind);
                        reader.ReadValueSafe(out byte value);
                        var card = new RewardCard { Kind = (RewardKind)kind, Value = value };
                        if (!card.IsKnown) { Malformed++; return; }
                        offer.Cards.Add(card);
                    }
                    if (offer.Taken >= offer.Cards.Count) offer.Taken = offer.Cards.Count > 0 ? 0 : -1;
                    // Offers of a floor this peer has not built (or has left) are not shown.
                    if (epoch == _net.BuiltEpoch) _told.Offers.Add(offer);
                }
                if (_anyApplied && unchecked((int)(seq - _lastSeq)) <= 0) return; // an older one
                _anyApplied = true;
                _lastSeq = seq;
            }
            catch (System.OverflowException)
            {
                Malformed++;
                return;
            }
            Applied++;
            rewards.RewardsOn = toldOn; // the host's say
            rewards.ApplyShown(toldSlot, _told);
        }

        void Log(string message) => Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}",
            string.IsNullOrEmpty(_net.Label) ? "[PhazelessNet] " + message : $"[PhazelessNet] {_net.Label}: {message}");
    }
}
