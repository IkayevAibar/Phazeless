using UnityEngine;

namespace Phazeless.Net
{
    /// <summary>
    /// Constants and bit-packing shared by every peer. Changing anything that alters what goes
    /// over the wire needs a new <see cref="Version"/>: peers with different versions refuse
    /// each other at connect.
    ///
    /// Messages (Netcode custom named messages, all unreliable, little-endian):
    ///
    ///  phz.pose   host -> clients, one per character, every <see cref="SnapshotEveryFixedSteps"/>
    ///             physics steps (30 Hz). 157 bytes with a sword, 147 without:
    ///               packed ulong  NetworkObjectId (1 - 2 bytes in practice)
    ///               uint          host time of the pose, in <see cref="StampUnit"/> seconds
    ///               byte          flags (<see cref="PoseLimp"/> ...)
    ///               byte          ActiveRagdoll.Strength * 255
    ///               float         ground height under the pelvis (valid with PoseHasGround)
    ///               Vector3       pelvis position
    ///               uint          pelvis rotation (smallest three, 10 bits each)
    ///               then per other body (12 bones, then the sword if there is one):
    ///               3 x short     position relative to the pelvis, <see cref="OffsetUnit"/> metres
    ///               uint          rotation
    ///
    ///  phz.world  host -> clients, the loose bodies of the arena (crates) by index, same rate,
    ///             231 bytes for 14 crates:
    ///               uint          host time
    ///               ushort        index of the first body in this message
    ///               byte          number of bodies (at most <see cref="MaxWorldBodiesPerMessage"/>)
    ///               per body:     Vector3 position, uint rotation
    ///
    ///  phz.intent client -> host, the sender's own character, every <see cref="IntentSendInterval"/>
    ///             seconds (60 Hz; once per frame below 60 fps), 31 bytes:
    ///               ushort        sequence number (older or repeated ones are dropped)
    ///               byte          flags (<see cref="IntentHasAim"/> ...; <see cref="IntentRun"/> is no longer sent)
    ///               2 x short     Move x, z * 32767
    ///               Vector3       aim point (valid with IntentHasAim)
    ///               2 x int       swing movement since the character spawned, cumulative,
    ///                             <see cref="SwingUnitsPerAim"/> per aim unit, wrapping
    ///               byte          number of ToggleLimp presses so far, wrapping
    ///               byte          number of Shove presses so far, wrapping
    ///               byte          what the sender chose to hold: 2 bits Loadout, a third that
    ///                             turns over with every press of a key for one. It goes on saying so;
    ///                             the host takes the first as what it starts with and a change as
    ///                             a key pressed (where keys change weapons: NetWorld.WeaponKeys)
    ///               byte          number of kick presses so far, wrapping (protocol 14)
    ///             The host takes differences of the cumulative values, so a lost packet loses
    ///             nothing: the next one carries it. The swing total only grows in frames with
    ///             Attack held, so growth that arrives in a packet whose Attack flag is already
    ///             clear (Attack was let go within the frames the packet covers) is still applied
    ///             under Attack: the host lets go one physics step later.
    ///
    ///  phz.dstate host -> clients, the dungeon only, reliable (ReliableSequenced): the whole
    ///             state of the run, sent when a client joins and whenever it changes. 42 bytes:
    ///               uint          the layout's signature (DungeonLayout.Signature)
    ///               int           seed of the first floor (floor n is built from seed + n)
    ///               int           floor (0 for the first)
    ///               byte x 3      rooms per floor, smallest and largest room edge (metres)
    ///               byte          flags: 1 = no enemies
    ///               byte          floors in a run (the last is the boss's); 0: no end
    ///               uint          host time at which this floor began, in StampUnit seconds
    ///               3 x uint      doors open, rooms awake, rooms cleared (one bit each)
    ///               byte          exit open
    ///               uint          sequence number (the client applies only newer ones)
    ///               uint          floor epoch: how many floors this session has built
    ///  phz.dready client -> host, the dungeon only, reliable: "I have built floor epoch E and
    ///             my layout's signature is S" (2 x uint). The host compares S with its own
    ///             and puts the client out if they differ; until then it sends the client no
    ///             loose-body snapshots for that floor.
    ///
    ///  phz.run    host -> clients, the dungeon only, reliable (ReliableSequenced): the run as the
    ///             host's RunRules has it, sent when a client joins, at once when the run ends or
    ///             begins anew, and at most every DungeonNetwork.RunMessageEvery seconds while a
    ///             number or a raise changes. 52 bytes and 3 per raise going on:
    ///               byte          RunPhase (0 playing, 1 won, 2 lost)
    ///               int           seed of the run
    ///               byte          floors in the run; byte the deepest floor reached (1 the first)
    ///               float         seconds played
    ///               per slot (4): byte present, ushort kills, ushort raises, ushort downs,
    ///                             byte DownCause, byte EnemyKind of the killer, byte killer's slot (255 none)
    ///               byte          raises going on (at most 4), each: byte slot down, byte slot
    ///                             raising, byte progress * 255
    ///             Who is down needs nothing of its own: a player down is a dead one (its health).
    ///             Clients ask for nothing here: a raise is the intent's IntentRaise held, and only
    ///             the host begins a new run.
    ///  phz.items  host -> clients that have built the floor, the dungeon only, reliable
    ///             (ReliableSequenced): all the weapons and shields lying about, sent whenever one
    ///             appears, goes, is set in motion or comes to rest, and to a client once it has
    ///             built the floor. 9 bytes and 19 per item:
    ///               uint          floor epoch
    ///               uint          host time of these poses
    ///               byte          how many
    ///               per item:     ushort id, byte ItemKind (bit 7: at rest), Vector3 position, uint rotation
    ///  phz.imove  host -> the same clients, unreliable, 30 Hz, only while an item is moving and
    ///             only about those that are: the same layout.
    ///  phz.take   client -> host, the dungeon only, reliable: "my character wants item I" or "puts
    ///             its shield down". 7 bytes: uint floor epoch, byte what (0, 1), ushort id. There
    ///             is no answer but what comes of it: the items and what the character holds.
    ///
    ///  phz.reward host -> one client, the dungeon only, reliable (ReliableSequenced): that client's
    ///             rewards between rooms, whole (NetRewards), sent when it joins, when it has built a
    ///             floor, and whenever they change (an offer made or taken, a new floor, a new run):
    ///               uint          sequence number (the client applies only newer ones)
    ///               uint          floor epoch the offers belong to (a client that has not built it shows none)
    ///               byte          the client's slot
    ///               byte          rewards on (1) or off (the host's -phazelessNoRewards)
    ///               byte n        upgrades taken, each: byte UpgradeId, byte count
    ///               byte          healing cards taken
    ///               byte g        gear given (the last 32 at most), each: byte ItemKind
    ///               byte m        offers on this floor, each: byte room, byte card taken (255 none),
    ///                             byte 1 while gear is being handed over, byte c cards (at most 3),
    ///                             each: byte RewardKind, byte UpgradeId or ItemKind
    ///  phz.choose client -> host, the dungeon only, reliable: "my player takes card C of its offer in
    ///             room R" (6 bytes: uint floor epoch, byte R, byte C). Whose choice it is is the sender's;
    ///             the host checks the rest (RunRewards.Choose) and answers with what comes of it, and a
    ///             refused one with phz.reward again.
    ///
    /// Everything else (who exists, what kind and colour, health, hits) goes through Netcode's
    /// reliable channel: spawn messages, NetworkVariables and an RPC on <see cref="NetCharacter"/>.
    ///
    /// Versions: 1 - players and the training dummy. 2 - a third kind of character, the
    /// skeleton (NetCharacterKind.Skeleton); a version 1 peer would not know how to build it.
    /// 3 - the dungeon: phz.dstate and phz.dready. 4 - the Committed combat mode: the second
    /// health pool in a character's health, and the intent flags Thrust and Heavy. The combat mode itself is not on the wire: only the
    /// host simulates, so its mode is the session's. 5 - loadouts: what a character holds is in
    /// its NetCharacterInfo, what its player wants in the intent. A shield needs nothing in the
    /// pose: it is part of the forearm. 6 - the type of a hit's damage goes with its number. 7 - items: phz.items, phz.imove,
    /// phz.take, a character's empty hands (NetCharacterInfo.EmptyHanded), and the press bit
    /// beside the loadout in the intent. 8 - the dagger, the second kind of enemy
    /// (NetCharacterInfo.Enemy), and other numbers for an item's kind and the press bit.
    /// 9 - the spear, the greatsword, the halberd, the axe, and bare hands. 10 - for what is heard
    /// and seen only: an unreliable RPC when a weapon is stopped by a weapon or a shield (14 bytes of
    /// its own), and which player struck a blow, in the hit's RPC. 11 - armour: what a character
    /// wears (NetCharacterInfo.Worn, a byte the host alone writes), and its kinds among the items.
    /// 12 - the run: phz.run, the floors of a run in phz.dstate (one byte more, 42), the boss
    /// (EnemyKind.Warden in NetCharacterInfo.Enemy), the raise flag in the intent (IntentRaise), and
    /// players that never get up by themselves. 13 - rewards between rooms: phz.reward, phz.choose.
    /// 14 - rare loot: a flags byte for every item in phz.items and phz.imove (the remains of the dead, not to be taken).
    /// 14 - the dash and the kick: two more counters in phz.intent (32 bytes); hazards in the rooms
    /// (built by both ends from the layout, the braziers among the loose bodies of phz.world).
    /// 14 - enemies that press: a reliable RPC for what an enemy shows of a blow to come (its glint,
    /// a slam's shock: AI.EnemyCue and its seconds, 2 bytes), the run's difficulty (two bits of
    /// phz.dstate's flags byte), the brute (EnemyKind.Brute) and an elite's trait (NetCharacterInfo.Elite).
    /// 15 - no dash and no run for players (19 December): phz.intent loses the dash counter (31 bytes)
    /// and the host ignores IntentRun in it; a hit's RPC says whether it was a critical blow (a bit
    /// of its type byte); a reliable RPC for what a reward card did (PerkCue: kind, point, a number);
    /// the upgrade ids of the new cards.
    /// 16 - stances and paths (19 December): phz.intent counts Tab presses (32 bytes); the stance a
    /// player fights in is in NetCharacterInfo; new kinds of PerkCue (a stance taken, a charge, the
    /// paths' tops); the upgrade ids of the paths.
    /// </summary>
    public static class NetProtocol
    {
        public const uint Magic = 0x315A4850; // "PHZ1"
        public const ushort Version = 16;
        public const ushort DefaultPort = 7777;
        /// <summary>Players in one session, the host included.</summary>
        public const int MaxPlayers = 4;

        public const string PoseMessage = "phz.pose";
        public const string WorldMessage = "phz.world";
        public const string IntentMessage = "phz.intent";
        public const string DungeonStateMessage = "phz.dstate";
        public const string DungeonReadyMessage = "phz.dready";
        public const string ItemsMessage = "phz.items";
        public const string ItemMotionMessage = "phz.imove";
        public const string TakeMessage = "phz.take";
        public const string RunMessage = "phz.run";
        public const string RewardMessage = "phz.reward";
        public const string ChooseMessage = "phz.choose";

        /// <summary>A snapshot is sent every this many physics steps: 30 Hz at 60 Hz physics.</summary>
        public const int SnapshotEveryFixedSteps = 2;
        /// <summary>Seconds a client shows the world behind the host's clock (three snapshots).</summary>
        public const float InterpolationDelay = 0.1f;
        /// <summary>Seconds between intent packets of a client.</summary>
        public const float IntentSendInterval = 1f / 60f;
        /// <summary>Seconds without an intent packet after which the host lets go of a client's controls.</summary>
        public const float IntentTimeout = 0.3f;

        /// <summary>Seconds per unit of a host time stamp (wraps after 119 hours, which the clients unwrap).</summary>
        public const double StampUnit = 1e-4;
        /// <summary>Metres per unit of a bone's position relative to the pelvis (range +-16 m).</summary>
        public const float OffsetUnit = 0.0005f;
        public const int SwingUnitsPerAim = 8192;
        /// <summary>Aim units of swing the host accepts from one packet (the aim square is 2 wide).</summary>
        public const float MaxSwingPerPacket = 4f;
        public const int MaxWorldBodiesPerMessage = 64;
        /// <summary>Largest coordinate the host accepts for an aim point.</summary>
        public const float MaxAimCoordinate = 10000f;

        // phz.pose flags
        public const byte PoseLimp = 1;
        public const byte PoseGrounded = 2;
        public const byte PoseHasGround = 4;
        public const byte PoseHasSword = 8;

        // phz.intent flags
        /// <summary>Run instead of walk. Players have none since protocol 15: the host ignores it, clients do not send it.</summary>
        public const byte IntentRun = 1;
        public const byte IntentHasAim = 2;
        public const byte IntentAttack = 4;
        public const byte IntentBlock = 8;
        public const byte IntentSwingIsWorld = 16;
        public const byte IntentThrust = 32;
        public const byte IntentHeavy = 64;
        /// <summary>Held: raise a friend who is down (the dungeon; protocol 12).</summary>
        public const byte IntentRaise = 128;
        /// <summary>Beside the loadout in the intent: turns over with every press of a weapon key.</summary>
        public const byte LoadoutPressed = 128;

        const float Sqrt2 = 1.41421356f;
        const uint IdentityRotation = 3u << 30 | 512u << 20 | 512u << 10 | 512u; // largest = w, the others about 0

        /// <summary>
        /// A unit quaternion in 32 bits: which component is the largest (2 bits) and the other
        /// three (10 bits each; they lie within +-1/sqrt 2). Worst error about 0.25 degrees.
        /// </summary>
        public static uint PackRotation(Quaternion q)
        {
            float ax = Mathf.Abs(q.x), ay = Mathf.Abs(q.y), az = Mathf.Abs(q.z), aw = Mathf.Abs(q.w);
            int largest = 0;
            float max = ax, value = q.x;
            if (ay > max) { largest = 1; max = ay; value = q.y; }
            if (az > max) { largest = 2; max = az; value = q.z; }
            if (aw > max) { largest = 3; value = q.w; }
            float norm = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            if (!(norm > 1e-6f) || float.IsInfinity(norm)) return IdentityRotation; // also NaN
            float scale = (value < 0f ? -1f : 1f) / norm; // q and -q are the same rotation

            float a, b, c;
            switch (largest)
            {
                case 0: a = q.y; b = q.z; c = q.w; break;
                case 1: a = q.x; b = q.z; c = q.w; break;
                case 2: a = q.x; b = q.y; c = q.w; break;
                default: a = q.x; b = q.y; c = q.z; break;
            }
            return (uint)largest << 30 | Pack10(a * scale) << 20 | Pack10(b * scale) << 10 | Pack10(c * scale);
        }

        public static Quaternion UnpackRotation(uint packed)
        {
            float a = Unpack10(packed >> 20), b = Unpack10(packed >> 10), c = Unpack10(packed);
            float d = Mathf.Sqrt(Mathf.Max(0f, 1f - a * a - b * b - c * c));
            Quaternion q;
            switch (packed >> 30)
            {
                case 0: q = new Quaternion(d, a, b, c); break;
                case 1: q = new Quaternion(a, d, b, c); break;
                case 2: q = new Quaternion(a, b, d, c); break;
                default: q = new Quaternion(a, b, c, d); break;
            }
            return q.normalized;
        }

        static uint Pack10(float v) => (uint)Mathf.Clamp(Mathf.RoundToInt((v / Sqrt2 + 0.5f) * 1023f), 0, 1023);
        static float Unpack10(uint bits) => ((bits & 1023u) / 1023f - 0.5f) * Sqrt2;

        public static short PackOffset(float metres)
        {
            if (float.IsNaN(metres)) return 0;
            return (short)Mathf.Clamp(Mathf.RoundToInt(metres / OffsetUnit), short.MinValue, short.MaxValue);
        }

        public static float UnpackOffset(short units) => units * OffsetUnit;

        public static uint PackStamp(double seconds) => unchecked((uint)(long)System.Math.Round(seconds / StampUnit));

        public static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        public static bool IsFinite(Vector3 v) => IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);
    }

    /// <summary>Turns the wrapping 32-bit host time stamps of one stream back into seconds.</summary>
    public struct StampUnwrapper
    {
        long _last;
        bool _any;

        public double Unwrap(uint stamp)
        {
            if (!_any)
            {
                _any = true;
                _last = stamp;
            }
            else
            {
                // The value nearest to the previous one that has these low 32 bits (may be earlier).
                _last += unchecked((int)(stamp - (uint)_last));
            }
            return _last * NetProtocol.StampUnit;
        }
    }
}
