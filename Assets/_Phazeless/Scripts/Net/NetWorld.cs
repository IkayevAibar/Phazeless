using System.Collections.Generic;
using Phazeless.CameraRig;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Phazeless.Net
{
    /// <summary>
    /// What a <see cref="NetSession"/> needs to know about the place it runs in: which scene the
    /// networked characters go into, which loose bodies (crates) exist besides the characters,
    /// where players spawn and which camera follows the local one. The game (SandboxNetwork)
    /// fills one in; a session never looks anything up globally, so several sessions can run
    /// side by side in one process, each in its own scene (the PlayMode tests do).
    /// </summary>
    public sealed class NetWorld
    {
        /// <summary>Scene the characters are put into. Invalid: wherever Netcode instantiates them.</summary>
        public Scene Scene;

        /// <summary>
        /// The loose bodies, in an order every peer agrees on: the host sends their poses by
        /// index and clients turn theirs into puppets. Peers build them from the same seed;
        /// <see cref="Signature"/> is how they check that they did.
        /// </summary>
        public IReadOnlyList<Rigidbody> LooseBodies = System.Array.Empty<Rigidbody>();

        /// <summary>Must be equal on host and client, or the host refuses the client (see <see cref="ComputeSignature"/>).</summary>
        public uint Signature;
        /// <summary>The same in words, for the refusal message and the log.</summary>
        public string Description = "";

        /// <summary>Preferred spawn point (feet) per player slot; the host uses the nearest free spot.</summary>
        public Vector3[] PlayerSpawns =
        {
            new Vector3(0f, 0f, 0f),
            new Vector3(-1.6f, 0f, -0.8f),
            new Vector3(1.6f, 0f, -0.8f),
            new Vector3(0f, 0f, -1.8f),
        };
        public Quaternion PlayerRotation = Quaternion.identity;
        /// <summary>
        /// Host: seconds after its death a player gets up again, where it fell. 0: stays down
        /// for the rest of the session.
        /// </summary>
        public float PlayerRespawnDelay;
        /// <summary>Health of every player's character; 0: what a Health has by default (100).</summary>
        public float PlayerMaxHealth;

        /// <summary>
        /// May players change what they hold with keys 1 to 4? The host's answer counts: without
        /// it (the dungeon) it only hears from a client's packets what that client starts with.
        /// </summary>
        public bool WeaponKeys = true;
        /// <summary>What the host's own player begins with. Null: Loadouts.Choice.</summary>
        public System.Func<Phazeless.Combat.Loadout> HostHolds;
        /// <summary>Host: what a player wears to begin with (the host's own player?). Null: nothing. A client has no say.</summary>
        public System.Func<bool, Phazeless.Combat.Outfit> PlayersWear;

        /// <summary>Follows the local player's character once it exists. May be null (headless tests).</summary>
        public FollowCamera Camera;

        /// <summary>
        /// Where a character may stand at all, besides being free (the dungeon: a walkable cell,
        /// not the void between rooms). Null: anywhere (the sandbox's arena is one floor).
        /// </summary>
        public System.Func<Vector3, bool> MayStand;

        readonly Collider[] _overlap = new Collider[4];

        /// <summary>The physics scene of <see cref="Scene"/> (the default one for an ordinary scene).</summary>
        public PhysicsScene PhysicsScene => Scene.IsValid() ? Scene.GetPhysicsScene() : Physics.defaultPhysicsScene;

        public static uint ComputeSignature(int seed, int looseBodyCount, float arenaSize)
        {
            unchecked
            {
                uint h = 2166136261u;
                h = (h ^ (uint)seed) * 16777619u;
                h = (h ^ (uint)looseBodyCount) * 16777619u;
                h = (h ^ (uint)Mathf.RoundToInt(arenaSize * 100f)) * 16777619u;
                return h;
            }
        }

        bool Fits(Vector3 feet) => (MayStand == null || MayStand(feet)) && IsFree(feet);

        /// <summary>
        /// True if a standing character fits at <paramref name="feet"/> without touching anything
        /// but the ground: no collider within a capsule from 0.15 m to 1.95 m above it, 0.45 m wide.
        /// </summary>
        public bool IsFree(Vector3 feet)
        {
            int hits = PhysicsScene.OverlapCapsule(feet + Vector3.up * 0.6f, feet + Vector3.up * 1.5f, 0.45f,
                _overlap, Physics.AllLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < _overlap.Length; i++) _overlap[i] = null;
            return hits == 0;
        }

        /// <summary>
        /// A free place to stand: <paramref name="preferred"/> if nothing is there, else the other
        /// spawn points, else rings around the preferred one. Falls back to the preferred point.
        /// Call Physics.SyncTransforms first if colliders were created or moved this frame.
        /// </summary>
        public Vector3 FindFreeSpot(Vector3 preferred)
        {
            if (Fits(preferred)) return preferred;
            foreach (var p in PlayerSpawns)
                if (Fits(p)) return p;
            for (float radius = 1.5f; radius <= 9f; radius += 1.5f)
            {
                for (int i = 0; i < 12; i++)
                {
                    float a = i * Mathf.PI / 6f;
                    var p = preferred + new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) * radius;
                    if (Fits(p)) return p;
                }
            }
            return preferred;
        }
    }
}
