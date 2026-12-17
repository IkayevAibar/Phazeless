using System.Collections.Generic;
using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>Why somebody did not get what it asked for.</summary>
    public enum ItemRefusal : byte
    {
        None = 0,
        /// <summary>Not there (any more): somebody was quicker, or there never was one.</summary>
        Gone,
        TooFar,
        /// <summary>A wall or a closed door is between.</summary>
        Blocked,
        /// <summary>Dead, limp, or nobody at all.</summary>
        Down,
        /// <summary>In the middle of a swing or a parry, for longer than the request waits.</summary>
        Busy,
        /// <summary>It holds the same already, or has no shield to put down.</summary>
        Useless,
    }

    /// <summary>
    /// The weapons, shields and armour lying about on one floor, and the one place where they change
    /// hands. Offline and on a co-op host it simulates them and answers requests
    /// (<see cref="AskToTake"/>, <see cref="AskToPutDown"/>); on a co-op client it only shows the
    /// host's (<see cref="Follows"/>).
    ///
    /// Requests are answered in the physics step, in the order they came: whoever asked first
    /// gets the item, the next one hears that it is gone. Taking is one act: the item goes, the
    /// hands hold it, and the weapon they held before falls; nothing is ever in two places or
    /// in none. A request made in mid swing waits <see cref="Patience"/> seconds for its end.
    ///
    /// There are at most <see cref="MaxItems"/>; one more and the one that has lain longest goes.
    /// The floor's end takes them all. It belongs to the Committed mode: in FreeAim nothing is dropped.
    /// </summary>
    public sealed class ItemField : MonoBehaviour
    {
        public const int MaxItems = 40;
        /// <summary>Metres (level) from the body to the middle of an item it can pick up.</summary>
        public const float Reach = 1.5f;
        /// <summary>What the host allows on top for a client, who sees itself and the item a little in the past.</summary>
        public const float RemoteSlack = 0.6f;
        /// <summary>Seconds a request waits for a swing or a parry to end.</summary>
        public const float Patience = 0.6f;
        /// <summary>What a hand lets go of keeps its speed, up to this (m/s): it should stay in the room.</summary>
        public const float MaxDropSpeed = 6f;
        const float ReachUp = 2.2f;
        const float FallenThrough = -2f;

        /// <summary>Shows another peer's items: simulates nothing, gives nothing away.</summary>
        public bool Follows { get; set; }
        public IReadOnlyList<DroppedItem> Items => _items;
        /// <summary>An item appeared, went, came to rest or was set in motion.</summary>
        public event System.Action Changed;
        public event System.Action<DroppedItem> Dropped;
        /// <summary>(who, what, its id) after it has changed hands.</summary>
        public event System.Action<SwordArmController, ItemKind, ushort> Taken;

        /// <summary>The number the next item gets. Whoever makes a new field hands the count on, so that a number is never used twice.</summary>
        public ushort NextId { get; set; } = 1;
        /// <summary>May an item lie here (on a floor, not in or on a wall)? Null: anywhere.</summary>
        public System.Func<Vector3, bool> MayLie;
        /// <summary>The nearest floor one can walk on. Null: where it is.</summary>
        public System.Func<Vector3, Vector3> NearestFloor;

        struct Request
        {
            public SwordArmController Arm;
            public bool PutDown;
            public ushort Id;
            /// <summary>Not an item of the field: this, from nowhere (a reward).</summary>
            public bool Gives;
            public ItemKind Kind;
            public float Slack, Until;
            public System.Action<ItemRefusal> Answer;
        }

        readonly List<DroppedItem> _items = new List<DroppedItem>();
        readonly List<Request> _requests = new List<Request>();
        readonly RaycastHit[] _hits = new RaycastHit[16];

        public DroppedItem Find(ushort id)
        {
            for (int i = 0; i < _items.Count; i++)
                if (_items[i] != null && _items[i].Id == id) return _items[i];
            return null;
        }

        // ------------------------------------------------------------------ dropping

        /// <summary>A new item, falling from here (<paramref name="remains"/>: one nobody can take, see <see cref="DroppedItem.Remains"/>). Null on a client.</summary>
        public DroppedItem Drop(ItemKind kind, ItemPose pose, bool remains = false)
        {
            if (Follows) return null;
            if (_items.Count >= MaxItems) RemoveOldest();
            pose.Velocity = Vector3.ClampMagnitude(pose.Velocity, MaxDropSpeed);
            var item = DroppedItem.Build(transform, NextId, kind, in pose);
            item.Remains = remains;
            NextId = NextId == ushort.MaxValue ? (ushort)1 : (ushort)(NextId + 1);
            _items.Add(item);
            item.Fall(in pose);
            Dropped?.Invoke(item);
            Changed?.Invoke();
            return item;
        }

        /// <summary>The hands of this character open (it is dead): the weapon falls, and the shield as a thing of its own.</summary>
        public void DropAll(SwordArmController arm)
        {
            if (Follows || arm == null || arm.Mode != CombatMode.Committed || arm.EmptyHanded || !arm.EnsureInitialized()) return;
            var weapon = arm.WeaponPose;
            var shield = arm.ShieldPose;
            bool hasShield = arm.Shield != null;
            var kind = arm.Loadout.Weapon();
            arm.LetGo();
            if (!Weapons.Of(kind).Nothing) Drop(kind, weapon);
            if (hasShield) Drop(ItemKind.Shield, shield);
            if (!arm.TryGetComponent<Armour>(out var armour) || armour.Worn.Nothing) return;
            var worn = armour.Worn;
            foreach (var slot in Slots)
                if (worn.In(slot) is ItemKind piece) Drop(piece, armour.PoseOf(piece));
            armour.Wear(default);
        }

        static readonly ArmourSlot[] Slots = { ArmourSlot.Body, ArmourSlot.Head };

        /// <summary>
        /// This dead character lets go of one thing (<paramref name="kind"/>), to be taken; the rest
        /// stays on it as it was. A piece of armour comes off alone. A weapon or a shield: the hands
        /// open, so the other hand's piece falls beside it as <see cref="DroppedItem.Remains"/> (seen,
        /// not taken). Returns the item, or null if it had no such thing (or on a client).
        /// </summary>
        public DroppedItem DropOne(SwordArmController arm, ItemKind kind)
        {
            if (Follows || arm == null || arm.Mode != CombatMode.Committed || arm.EmptyHanded || !arm.EnsureInitialized()) return null;
            if (Armours.Of(kind) is ArmourSpec spec)
            {
                if (!arm.TryGetComponent<Armour>(out var armour) || armour.Worn.In(spec.Slot) != kind) return null;
                var pose = armour.PoseOf(kind);
                var other = armour.Worn.In(spec.Slot == ArmourSlot.Head ? ArmourSlot.Body : ArmourSlot.Head);
                armour.Wear(other.HasValue ? Outfit.Of(other.Value) : default);
                return Drop(kind, pose);
            }
            var weapon = arm.WeaponPose;
            var board = arm.ShieldPose;
            bool hasShield = arm.Shield != null;
            var held = arm.Loadout.Weapon();
            bool heldDrops = kind == held && !Weapons.Of(held).Nothing, shieldDrops = kind == ItemKind.Shield && hasShield;
            if (!heldDrops && !shieldDrops) return null;
            arm.LetGo();
            DroppedItem chosen = null;
            if (!Weapons.Of(held).Nothing)
            {
                var d = Drop(held, weapon, remains: !heldDrops);
                if (heldDrops) chosen = d;
            }
            if (hasShield)
            {
                var d = Drop(ItemKind.Shield, board, remains: !shieldDrops);
                if (shieldDrops) chosen = d;
            }
            return chosen;
        }

        void RemoveOldest()
        {
            // The list is in the order they fell; one still in the air only goes if nothing lies.
            // The remains of the dead go first: nobody can take them anyway.
            int at = -1;
            for (int i = 0; i < _items.Count && at < 0; i++)
                if (_items[i].AtRest && _items[i].Remains) at = i;
            for (int i = 0; i < _items.Count && at < 0; i++)
                if (_items[i].AtRest) at = i;
            if (at < 0) at = 0;
            Remove(_items[at]);
        }

        void Remove(DroppedItem item)
        {
            _items.Remove(item);
            if (item == null) return;
            item.gameObject.SetActive(false); // at once; Destroy acts at the end of the frame
            Destroy(item.gameObject);
        }

        // ------------------------------------------------------------------ changing hands

        /// <summary>This character wants that item. One request per character: a new one takes the place of one that still waits.</summary>
        public void AskToTake(SwordArmController arm, ushort id, float slack = 0f, System.Action<ItemRefusal> answer = null) =>
            Ask(new Request { Arm = arm, Id = id, Slack = slack, Answer = answer });

        /// <summary>
        /// This character is given a new item of this kind (a reward chosen at an altar): as if it
        /// took one lying at its feet. What it held or wore in that place falls there, as with
        /// <see cref="AskToTake"/>; it waits for a swing's end in the same way.
        /// </summary>
        public void AskToGive(SwordArmController arm, ItemKind kind, System.Action<ItemRefusal> answer = null) =>
            Ask(new Request { Arm = arm, Gives = true, Kind = kind, Answer = answer });

        public void AskToPutDown(SwordArmController arm, System.Action<ItemRefusal> answer = null) =>
            Ask(new Request { Arm = arm, PutDown = true, Answer = answer });

        void Ask(Request request)
        {
            if (Follows || request.Arm == null)
            {
                request.Answer?.Invoke(ItemRefusal.Down);
                return;
            }
            request.Until = Time.fixedTime + Patience;
            for (int i = 0; i < _requests.Count; i++)
            {
                if (_requests[i].Arm != request.Arm) continue;
                var old = _requests[i];
                // The same again (the key was hit twice): the first keeps its turn.
                if (old.PutDown == request.PutDown && old.Id == request.Id && old.Gives == request.Gives && old.Kind == request.Kind) return;
                _requests.RemoveAt(i);
                old.Answer?.Invoke(ItemRefusal.Busy);
                break;
            }
            _requests.Add(request);
        }

        void AnswerRequests()
        {
            for (int i = 0; i < _requests.Count; i++)
            {
                var r = _requests[i];
                var why = r.PutDown ? PutDownShield(r.Arm) : r.Gives ? Give(r.Arm, r.Kind) : Take(r.Arm, r.Id, r.Slack);
                if (why == ItemRefusal.Busy && Time.fixedTime < r.Until) continue;
                _requests.RemoveAt(i--);
                r.Answer?.Invoke(why);
            }
        }

        static ItemRefusal MayUseHands(SwordArmController arm)
        {
            if (arm == null || !arm.isActiveAndEnabled || arm.Mode != CombatMode.Committed || arm.EmptyHanded) return ItemRefusal.Down;
            var health = arm.GetComponent<Health>();
            var body = arm.GetComponent<ActiveRagdoll>();
            if (body == null || body.IsLimp || (health != null && health.IsDead)) return ItemRefusal.Down;
            return arm.CanChangeHands ? ItemRefusal.None : ItemRefusal.Busy;
        }

        ItemRefusal Take(SwordArmController arm, ushort id, float slack)
        {
            var item = Find(id);
            if (item == null || item.Remains) return ItemRefusal.Gone;
            var why = MayUseHands(arm);
            if (why == ItemRefusal.Down) return why;
            if (!IsUseful(arm, arm.Loadout, item.Kind)) return ItemRefusal.Useless;
            var from = arm.GetComponent<ActiveRagdoll>().Pelvis.position;
            if (!InReach(from, item, slack)) return ItemRefusal.TooFar;
            if (!InTheOpen(from, item)) return ItemRefusal.Blocked;
            if (why != ItemRefusal.None) return why;
            return Hand(arm, item, item.Kind, id);
        }

        ItemRefusal Give(SwordArmController arm, ItemKind kind)
        {
            var why = MayUseHands(arm);
            if (why == ItemRefusal.Down) return why;
            if (!IsUseful(arm, arm.Loadout, kind) || (Armours.IsArmour(kind) && !ArmourSettings.InUse)) return ItemRefusal.Useless;
            if (why != ItemRefusal.None) return why;
            return Hand(arm, null, kind, 0);
        }

        /// <summary>Into the hands, or on: <paramref name="item"/> (null: one from nowhere) of this kind. What was there falls.</summary>
        ItemRefusal Hand(SwordArmController arm, DroppedItem item, ItemKind kind, ushort id)
        {
            if (Armours.Of(kind) is ArmourSpec spec)
            {
                if (!ArmourSettings.InUse) return ItemRefusal.Useless;
                // What was there comes off and falls at its feet.
                var armour = Armour.On(arm.gameObject);
                var old = armour.Worn.In(spec.Slot);
                var falls = old.HasValue ? armour.PoseOf(old.Value) : default;
                falls.Velocity *= 0.5f;
                if (item != null) Remove(item);
                armour.Wear(armour.Worn.With(kind));
                if (old.HasValue) Drop(old.Value, falls);
                Taken?.Invoke(arm, kind, id);
                Changed?.Invoke();
                return ItemRefusal.None;
            }
            var before = arm.Loadout;
            var after = before.With(kind);
            Loadouts.LeftOver(before, after, out bool weapon, out bool shield);
            ItemPose pose = arm.WeaponPose, board = arm.ShieldPose;
            if (item != null) Remove(item);
            arm.Equip(after);
            // Let go of beside the body, not thrown: half the hand's speed.
            pose.Velocity *= 0.5f;
            board.Velocity *= 0.5f;
            if (weapon) Drop(before.Weapon(), pose);
            if (shield) Drop(ItemKind.Shield, board);
            Taken?.Invoke(arm, kind, id);
            Changed?.Invoke();
            return ItemRefusal.None;
        }

        ItemRefusal PutDownShield(SwordArmController arm)
        {
            var why = MayUseHands(arm);
            if (why == ItemRefusal.Down) return why;
            if (arm.Shield == null) return ItemRefusal.Useless;
            if (why != ItemRefusal.None) return why;
            var pose = arm.ShieldPose;
            arm.Equip(arm.Loadout.WithoutShield());
            pose.Velocity *= 0.5f;
            Drop(ItemKind.Shield, pose);
            return ItemRefusal.None;
        }

        /// <summary>Would taking this change anything? (A second sword or shield would not.)</summary>
        public static bool IsUseful(Loadout held, ItemKind item) => held.With(item) != held;

        /// <summary>The same for anything: armour is of use to a body that does not wear the like.</summary>
        public static bool IsUseful(Component body, Loadout held, ItemKind item)
        {
            if (!Armours.IsArmour(item)) return IsUseful(held, item);
            var worn = Armour.WornBy(body);
            return worn.With(item) != worn;
        }

        public static bool InReach(Vector3 pelvis, DroppedItem item, float slack = 0f)
        {
            var to = item.Center - pelvis;
            if (Mathf.Abs(to.y) > ReachUp) return false;
            to.y = 0f;
            return to.magnitude <= Reach + slack;
        }

        /// <summary>No wall, pillar or closed door between. Bodies, items and loose things (crates) do not count.</summary>
        public bool InTheOpen(Vector3 pelvis, DroppedItem item)
        {
            int bodies = LayerMask.NameToLayer(ActiveRagdoll.BodyLayerName);
            int mask = Physics.DefaultRaycastLayers;
            if (bodies >= 0) mask &= ~(1 << bodies);
            var to = item.Center + Vector3.up * 0.15f - pelvis;
            float length = to.magnitude;
            if (length < 1e-3f) return true;
            int n = gameObject.scene.GetPhysicsScene().Raycast(pelvis, to / length, _hits, length, mask, QueryTriggerInteraction.Ignore);
            bool open = true;
            for (int i = 0; i < n; i++)
            {
                var body = _hits[i].rigidbody;
                if (body == null || body.isKinematic) open = false;
                _hits[i] = default;
            }
            return open;
        }

        /// <summary>The item this body would pick up: the nearest useful one in reach that is roughly in front, or at its feet.</summary>
        public DroppedItem NearestFor(ActiveRagdoll body, Loadout held)
        {
            if (body == null || body.Parts == null || body.Parts.Length == 0) return null;
            var pelvis = body.Pelvis.position;
            var forward = body.Pelvis.rotation * Vector3.forward;
            forward.y = 0f;
            forward.Normalize();
            DroppedItem best = null;
            float bestAt = float.MaxValue;
            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                if (item == null || !item.Shown || item.Remains || !IsUseful(body, held, item.Kind) || !InReach(pelvis, item)) continue;
                var to = item.Center - pelvis;
                to.y = 0f;
                float d = to.magnitude;
                if (d >= bestAt || (d > 0.6f && Vector3.Dot(to / d, forward) < 0.35f)) continue; // 70 degrees to either side
                if (!InTheOpen(pelvis, item)) continue;
                best = item;
                bestAt = d;
            }
            return best;
        }

        // ------------------------------------------------------------------ falling and lying

        void FixedUpdate()
        {
            if (Follows) return;
            AnswerRequests();
            bool changed = false;
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                var item = _items[i];
                if (item == null) { _items.RemoveAt(i); changed = true; continue; }
                if (item.AtRest)
                {
                    if (!item.LostItsSupport) continue;
                    item.Fall(new ItemPose { Position = item.Body.position, Rotation = item.Body.rotation });
                    changed = true;
                    continue;
                }
                bool through = item.Body.position.y < FallenThrough;
                if (!through && !item.Settles(Time.fixedDeltaTime)) continue;
                changed = true;
                var at = item.Center;
                if (!through && (MayLie == null || MayLie(at))) item.Rest();
                else
                {
                    // In a wall, on top of one, under the floor: laid on the nearest floor instead.
                    item.Rescues++;
                    var floor = NearestFloor != null ? NearestFloor(at) : new Vector3(at.x, 0f, at.z);
                    var flat = item.FlatAt(floor);
                    Phazeless.Core.RigidbodyPuppet.Pose(item.Body, flat.Position, flat.Rotation);
                    item.Rest();
                }
            }
            if (changed) Changed?.Invoke();
        }

        // ------------------------------------------------------------------ a co-op client

        /// <summary>Client: an item the host has told of, not shown yet.</summary>
        public DroppedItem AddDisplay(ushort id, ItemKind kind, Vector3 position, Quaternion rotation, bool remains = false)
        {
            var item = DroppedItem.Build(transform, id, kind, new ItemPose { Position = position, Rotation = rotation });
            item.Remains = remains;
            item.BecomeDisplay();
            item.Shown = false;
            _items.Add(item);
            return item;
        }

        public void RemoveDisplay(DroppedItem item) => Remove(item);
    }
}
