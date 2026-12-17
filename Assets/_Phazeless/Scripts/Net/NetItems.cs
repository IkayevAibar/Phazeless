using System.Collections.Generic;
using Phazeless.Combat;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Phazeless.Net
{
    /// <summary>
    /// The dungeon's items (<see cref="ItemField"/>) in a session; the messages are described in
    /// <see cref="NetProtocol"/>. The host's field is the only one that decides anything: it
    /// drops, simulates and gives. Clients that have built the floor are sent the whole list
    /// whenever it changes (it is small, and a list cannot get out of step), and the poses of
    /// items in motion while they move. An item at rest costs nothing.
    ///
    /// A client's request (phz.take) names an item and nothing else; whose character wants it is
    /// the sender's, and the host's field checks the rest: that the item is still there, the
    /// distance, what is between, the state of the body.
    /// </summary>
    public sealed class NetItems
    {
        const int HeaderBytes = 9, ItemBytes = 20, TakeBytes = 7;
        const byte AtRestBit = 0x80;
        /// <summary>In an item's flags byte: the remains of the dead, not to be taken (DroppedItem.Remains).</summary>
        const byte RemainsFlag = 0x01;

        readonly DungeonNetwork _net;
        ItemField _field;
        bool _dirty;
        int _step;

        /// <summary>What each client's character held when it went, and where: for when its player leaves.</summary>
        readonly Dictionary<ulong, Held> _held = new Dictionary<ulong, Held>();
        struct Held
        {
            public Loadout Loadout;
            public ItemPose Weapon, Shield, Body, Head;
            public Outfit Worn;
        }

        sealed class Shown
        {
            public DroppedItem Item;
            public PoseTimeline Timeline;
            public double Since;      // host time at which it appears
            public double RestsFrom = double.PositiveInfinity; // host time from which it lies still
        }
        readonly Dictionary<ushort, Shown> _shown = new Dictionary<ushort, Shown>();
        readonly List<ushort> _gone = new List<ushort>();
        readonly HashSet<ushort> _listed = new HashSet<ushort>();
        readonly Vector3[] _position = new Vector3[1];
        readonly Quaternion[] _rotation = new Quaternion[1];
        StampUnwrapper _stamps;

        // For logs and tests.
        public int ListsSent { get; private set; }
        public int MotionsSent { get; private set; }
        public int LastListBytes { get; private set; }
        public int RequestsSent { get; private set; }
        public int RequestsReceived { get; private set; }
        public int RequestsRefused { get; private set; }
        public ItemRefusal LastRefusal { get; private set; }
        public int Malformed { get; private set; }

        public NetItems(DungeonNetwork net) => _net = net;

        bool Hosting => _net.Session != null && _net.Session.IsHost;

        /// <summary>A floor's field has been made.</summary>
        internal void Watch(ItemField field)
        {
            if (_field == field) return;
            _field = field;
            _shown.Clear(); // the old floor's items went with it
            _held.Clear();
            field.Changed += () => { if (_field == field) _dirty = true; };
        }

        internal void Begin(NetSession session)
        {
            var messaging = session.Manager.CustomMessagingManager;
            _held.Clear();
            _stamps = default;
            if (session.IsHost) messaging.RegisterNamedMessageHandler(NetProtocol.TakeMessage, OnTake);
            else
            {
                messaging.RegisterNamedMessageHandler(NetProtocol.ItemsMessage, (sender, reader) => OnPoses(sender, reader, whole: true));
                messaging.RegisterNamedMessageHandler(NetProtocol.ItemMotionMessage, (sender, reader) => OnPoses(sender, reader, whole: false));
            }
        }

        internal void End()
        {
            _shown.Clear();
            _held.Clear();
        }

        // ------------------------------------------------------------------ host

        /// <summary>Once per physics step: the list if it has changed, else the items in motion at the snapshots' rate.</summary>
        internal void Step()
        {
            if (!Hosting || _field == null) return;
            _step++;
            if (_dirty)
            {
                _dirty = false;
                foreach (var id in _net.ReadyClients()) SendAll(id);
                return;
            }
            if (_step % NetProtocol.SnapshotEveryFixedSteps != 0) return;
            int moving = 0;
            foreach (var item in _field.Items) if (!item.AtRest) moving++;
            if (moving == 0) return;
            foreach (var id in _net.ReadyClients())
            {
                Send(id, NetProtocol.ItemMotionMessage, moving, onlyMoving: true, NetworkDelivery.Unreliable);
                MotionsSent++;
            }
        }

        internal void SendAll(ulong clientId)
        {
            if (!Hosting || _field == null) return;
            LastListBytes = Send(clientId, NetProtocol.ItemsMessage, _field.Items.Count, onlyMoving: false, NetworkDelivery.ReliableSequenced);
            ListsSent++;
        }

        int Send(ulong clientId, string message, int count, bool onlyMoving, NetworkDelivery delivery)
        {
            using (var writer = new FastBufferWriter(HeaderBytes + count * ItemBytes, Allocator.Temp))
            {
                writer.WriteValueSafe(_net.Epoch);
                writer.WriteValueSafe(NetProtocol.PackStamp(Time.fixedTimeAsDouble));
                writer.WriteValueSafe((byte)count);
                foreach (var item in _field.Items)
                {
                    if (onlyMoving && item.AtRest) continue;
                    writer.WriteValueSafe(item.Id);
                    writer.WriteValueSafe((byte)((byte)item.Kind | (item.AtRest ? AtRestBit : 0)));
                    writer.WriteValueSafe((byte)(item.Remains ? RemainsFlag : 0));
                    writer.WriteValueSafe(item.Body.position);
                    writer.WriteValueSafe(NetProtocol.PackRotation(item.Body.rotation));
                }
                _net.Session.Manager.CustomMessagingManager.SendNamedMessage(message, clientId, writer, delivery);
                return writer.Length;
            }
        }

        void OnTake(ulong sender, FastBufferReader reader)
        {
            var session = _net.Session;
            if (session == null || !session.IsHost || sender == session.Manager.LocalClientId) return;
            if (reader.Length - reader.Position != TakeBytes) { Malformed++; return; }
            reader.ReadValueSafe(out uint epoch);
            reader.ReadValueSafe(out byte what);
            reader.ReadValueSafe(out ushort id);
            if (what > 1) { Malformed++; return; }
            RequestsReceived++;
            var character = session.PlayerOf(sender);
            if (epoch != _net.Epoch || _field == null) Answered(ItemRefusal.Gone); // about a floor that is no more
            else if (character == null || !character.IsSpawned || character.SwordArm == null) Answered(ItemRefusal.Down);
            else if (what == 1) _field.AskToPutDown(character.SwordArm, Answered);
            else _field.AskToTake(character.SwordArm, id, ItemField.RemoteSlack, Answered);
        }

        void Answered(ItemRefusal why)
        {
            if (why == ItemRefusal.None) return;
            RequestsRefused++;
            LastRefusal = why;
        }

        /// <summary>A client's character is going (its player has left, or a new body takes its place): what it holds, and where.</summary>
        internal void Remember(NetCharacter character)
        {
            var arm = character.SwordArm;
            if (arm == null || arm.Sword == null || arm.Sword.Body == null) return;
            var held = new Held { Loadout = arm.Loadout, Weapon = arm.WeaponPose, Shield = arm.ShieldPose, Worn = Armour.WornBy(arm) };
            if (held.Worn.Body is ItemKind body) held.Body = character.Armour.PoseOf(body);
            if (held.Worn.Head is ItemKind head) held.Head = character.Armour.PoseOf(head);
            _held[character.OwnerClientId] = held;
        }

        /// <summary>The player has left: what it held stays here, on the floor where it stood.</summary>
        internal void DropWhatItHeld(ulong clientId)
        {
            if (!_held.TryGetValue(clientId, out var held)) return;
            _held.Remove(clientId);
            if (!Hosting || _field == null || CombatSettings.CurrentMode != CombatMode.Committed) return;
            if (!Weapons.Of(held.Loadout.Weapon()).Nothing) _field.Drop(held.Loadout.Weapon(), held.Weapon);
            if (held.Loadout.HasShield()) _field.Drop(ItemKind.Shield, held.Shield);
            if (held.Worn.Body is ItemKind body) _field.Drop(body, held.Body);
            if (held.Worn.Head is ItemKind head) _field.Drop(head, held.Head);
        }

        // ------------------------------------------------------------------ client

        /// <summary>This peer's player asks for an item, or to put its shield down.</summary>
        internal void Ask(bool putDown, ushort id)
        {
            var session = _net.Session;
            if (session == null || !session.IsClientOnline || session.Manager == null || !session.Manager.IsListening) return;
            using (var writer = new FastBufferWriter(TakeBytes, Allocator.Temp))
            {
                writer.WriteValueSafe(_net.BuiltEpoch);
                writer.WriteValueSafe((byte)(putDown ? 1 : 0));
                writer.WriteValueSafe(id);
                session.Manager.CustomMessagingManager.SendNamedMessage(NetProtocol.TakeMessage, NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableSequenced);
            }
            RequestsSent++;
        }

        void OnPoses(ulong sender, FastBufferReader reader, bool whole)
        {
            var session = _net.Session;
            if (session == null || session.IsHost || sender != NetworkManager.ServerClientId || _field == null) return;
            if (reader.Length - reader.Position < HeaderBytes) { Malformed++; return; }
            reader.ReadValueSafe(out uint epoch);
            reader.ReadValueSafe(out uint stamp);
            reader.ReadValueSafe(out byte count);
            if (reader.Length - reader.Position != count * ItemBytes) { Malformed++; return; }
            double at = _stamps.Unwrap(stamp);
            if (epoch != _net.BuiltEpoch) return; // another floor's
            _listed.Clear();
            for (int i = 0; i < count; i++)
            {
                reader.ReadValueSafe(out ushort id);
                reader.ReadValueSafe(out byte kind);
                reader.ReadValueSafe(out byte flags);
                reader.ReadValueSafe(out Vector3 position);
                reader.ReadValueSafe(out uint rotation);
                bool rests = (kind & AtRestBit) != 0;
                kind = (byte)(kind & 0x7F);
                if (!Loadouts.IsKnownItem(kind) || !NetProtocol.IsFinite(position)) { Malformed++; continue; }
                _listed.Add(id);
                if (!_shown.TryGetValue(id, out var shown))
                {
                    if (!whole) continue; // the list will tell of it (or has told that it is gone)
                    shown = new Shown
                    {
                        Item = _field.AddDisplay(id, (ItemKind)kind, position, NetProtocol.UnpackRotation(rotation), (flags & RemainsFlag) != 0),
                        Timeline = new PoseTimeline(1),
                        Since = at,
                    };
                    _shown[id] = shown;
                }
                int slot = shown.Timeline.Begin(at);
                if (slot < 0) continue; // older than what is known
                shown.Timeline.Positions(slot)[0] = position;
                shown.Timeline.Rotations(slot)[0] = NetProtocol.UnpackRotation(rotation);
                if (!rests) shown.RestsFrom = double.PositiveInfinity;
                else if (double.IsPositiveInfinity(shown.RestsFrom)) shown.RestsFrom = at;
            }
            if (!whole) return;
            _gone.Clear();
            foreach (var pair in _shown)
                if (!_listed.Contains(pair.Key)) _gone.Add(pair.Key);
            foreach (var id in _gone)
            {
                _field.RemoveDisplay(_shown[id].Item);
                _shown.Remove(id);
            }
        }

        /// <summary>Every frame: the items where the host had them at the time this client shows.</summary>
        internal void Show()
        {
            var session = _net.Session;
            if (session == null || !session.IsClientOnline || !session.ShowWorld || _shown.Count == 0) return;
            double now = session.RenderTime;
            if (double.IsNegativeInfinity(now)) return;
            foreach (var shown in _shown.Values)
            {
                if (shown.Item == null) continue;
                if (shown.Timeline.Sample(now, _position, _rotation, out _) == PoseSampleResult.None) continue;
                shown.Item.Show(_position[0], _rotation[0], now >= shown.RestsFrom);
                if (now >= shown.Since) shown.Item.Shown = true;
            }
        }
    }
}
