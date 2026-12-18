using System.Collections.Generic;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// A built floor of the dungeon: the root of everything <see cref="DungeonBuilder"/> made
    /// for one layout, and handles on the parts that change (doors, crates, exit).
    /// Destroying this object removes the floor.
    /// </summary>
    public sealed class DungeonWorld : MonoBehaviour
    {
        public DungeonLayout Layout { get; internal set; }
        public IDungeonModules Modules { get; internal set; }
        /// <summary>Door i joins room i and room i + 1, as in the layout.</summary>
        public readonly List<DungeonDoor> Doors = new List<DungeonDoor>();
        /// <summary>The loose bodies: every room's crates, then the braziers (Hazards), in the same order on every peer.</summary>
        public readonly List<Rigidbody> Crates = new List<Rigidbody>();
        /// <summary>The floor's hazards (DungeonHazards), built from the layout.</summary>
        public readonly List<Hazard> Hazards = new List<Hazard>();
        /// <summary>This peer deals the hazards' damage (offline, the host); a co-op client only shows them.</summary>
        public bool Simulates = true;
        /// <summary>Seconds since the floor began, on the clock of the peer that decides (a client: the host's, as it shows the world). Null: the local clock.</summary>
        public System.Func<double> Clock;
        /// <summary>The fixed colliders made from the layout, by kind: floors, then walls, inner walls and pillars in the layout's order.</summary>
        public readonly List<BoxCollider> FloorColliders = new List<BoxCollider>();
        public readonly List<BoxCollider> SolidColliders = new List<BoxCollider>();
        public GameObject Exit { get; internal set; }
        public bool ExitActive { get; private set; }

        public void SetExitActive(bool active)
        {
            ExitActive = active;
            Modules?.SetExitActive(Exit, active);
        }
    }

    /// <summary>
    /// Builds a <see cref="DungeonLayout"/> into the scene. The colliders and bodies come from
    /// the layout (so the physics is the same whatever the dungeon looks like); the looks come
    /// from an <see cref="IDungeonModules"/>. All of it on the Default layer, as the sandbox's
    /// arena: fixed colliders for floors, walls and pillars, a body for every crate, a
    /// kinematic body for every door leaf. Uses no random numbers: the layout decided everything.
    /// </summary>
    public static class DungeonBuilder
    {
        /// <summary>Metres a door leaf sinks when it opens: all of it below the floor.</summary>
        public const float DoorTravel = DungeonLayout.WallHeight + 0.1f;

        public static DungeonWorld Build(DungeonLayout layout, IDungeonModules modules, Transform parent)
        {
            var root = new GameObject($"Dungeon Floor {layout.Parameters.Floor + 1} (seed {layout.Seed})");
            if (parent != null) root.transform.SetParent(parent, false);
            var world = root.AddComponent<DungeonWorld>();
            world.Layout = layout;
            world.Modules = modules;
            modules.Begin(layout);

            var colliders = new GameObject("Colliders").transform;
            colliders.SetParent(root.transform, false);
            var looks = new GameObject("Looks").transform;
            looks.SetParent(root.transform, false);
            float h = DungeonLayout.WallHeight;

            // Floors: a thin box under every room and corridor (with its walls), top at y = 0.
            foreach (var area in layout.FloorAreas())
                world.FloorColliders.Add(StaticBox(colliders, "Floor", area, -0.5f, 0f));
            for (int r = 0; r < layout.Rooms.Count; r++) modules.Floor(looks, layout.Rooms[r].Interior.Inflated(DungeonLayout.WallThickness), r);
            foreach (var d in layout.Doors)
                if (OutsideTheRooms(layout, d.Corridor, out var between)) modules.Floor(looks, between, -1);

            // Walls and pillars.
            foreach (var s in layout.Solids)
            {
                world.SolidColliders.Add(StaticBox(colliders, s.Kind.ToString(), s.Area, 0f, h));
                var seen = s;
                if (s.Room < 0 && !OutsideTheRooms(layout, s.Area, out seen.Area)) continue; // all of it is in the rooms' walls
                var look = s.Kind == SolidKind.Pillar ? modules.Pillar(looks, seen, h) : modules.Wall(looks, seen, h);
                Prepare(look);
                Cutaway(look, seen.Area, h, PrimitiveDungeonModules.CutHeight);
            }

            // Doors: a kinematic leaf in each doorway, closed, and its frame.
            foreach (var d in layout.Doors)
            {
                Prepare(modules.DoorFrame(looks, d, h));
                var go = new GameObject("Door " + d.Index);
                go.transform.SetParent(root.transform, false);
                var c = d.Leaf.Center;
                go.transform.position = new Vector3(c.x, 0f, c.y);
                var box = go.AddComponent<BoxCollider>();
                box.size = new Vector3(d.Leaf.Width, h, d.Leaf.Depth);
                box.center = new Vector3(0f, h * 0.5f, 0f);
                var body = go.AddComponent<Rigidbody>();
                body.isKinematic = true;
                body.interpolation = RigidbodyInterpolation.Interpolate;
                var leaf = modules.DoorLeaf(go.transform, d, h);
                Prepare(leaf);
                Cutaway(leaf, d.Leaf, h, PrimitiveDungeonModules.DoorCutHeight);
                var door = go.AddComponent<DungeonDoor>();
                door.Init(d.Index, body, DoorTravel);
                world.Doors.Add(door);
            }

            // Loose crates.
            foreach (var room in layout.Rooms)
                foreach (var crate in room.Crates)
                {
                    var go = new GameObject("Crate");
                    go.transform.SetParent(root.transform, false);
                    go.transform.SetPositionAndRotation(new Vector3(crate.Position.x, crate.Size * 0.5f + 0.01f, crate.Position.y), Quaternion.Euler(0f, crate.Yaw, 0f));
                    go.AddComponent<BoxCollider>().size = Vector3.one * crate.Size;
                    var rb = go.AddComponent<Rigidbody>();
                    rb.mass = 15f * crate.Size * crate.Size * crate.Size + 2f; // as the sandbox's crates
                    Prepare(modules.Crate(go.transform, crate.Size));
                    world.Crates.Add(rb);
                }

            // Hazards, from their own random numbers (the layout above is what it always was for the seed).
            if (DungeonHazards.Enabled) Hazard.BuildAll(world, DungeonHazards.Make(layout));

            foreach (var room in layout.Rooms) Prepare(modules.RoomLight(looks, room));
            world.Exit = modules.Exit(looks, layout.Exit, DungeonLayout.ExitRadius);
            Prepare(world.Exit);
            world.SetExitActive(false);
            if (layout.BossRoom >= 0) world.Exit.SetActive(false); // the boss's floor has no way down: none is shown

            // Physics.autoSyncTransforms is off: PhysX must know all of this before the first
            // ground probe (see SandboxBootstrap).
            Physics.SyncTransforms();
            return world;
        }

        /// <summary>
        /// What is to be seen of a corridor's floor or wall: the part between the rooms' outer
        /// walls. The layout has it run on through those walls, which is right for the colliders;
        /// shown like that, two surfaces lie in one plane there and flicker. False: nothing is left.
        /// </summary>
        static bool OutsideTheRooms(DungeonLayout layout, Box2 area, out Box2 seen)
        {
            seen = area;
            foreach (var room in layout.Rooms)
            {
                var r = room.Interior.Inflated(DungeonLayout.WallThickness);
                if (!r.Overlaps(seen)) continue;
                if (r.MinX <= seen.MinX && r.MaxX >= seen.MaxX) // the room lies before or behind it along z
                {
                    if (r.MinZ <= seen.MinZ) seen.MinZ = r.MaxZ; else seen.MaxZ = r.MinZ;
                }
                else
                {
                    if (r.MinX <= seen.MinX) seen.MinX = r.MaxX; else seen.MaxX = r.MinX;
                }
                if (seen.Width < 0.01f || seen.Depth < 0.01f) return false;
            }
            return true;
        }

        static BoxCollider StaticBox(Transform parent, string name, Box2 area, float bottom, float top)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var c = area.Center;
            go.transform.position = new Vector3(c.x, (bottom + top) * 0.5f, c.y);
            var box = go.AddComponent<BoxCollider>();
            box.size = new Vector3(area.Width, top - bottom, area.Depth);
            return box;
        }

        /// <summary>A module's visual may not collide: whatever colliders it brought are removed at once.</summary>
        static void Prepare(GameObject look)
        {
            if (look == null) return;
            foreach (var c in look.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
        }

        static void Cutaway(GameObject look, Box2 area, float height, float cutHeight)
        {
            if (look == null) return;
            var c = area.Center;
            var cut = look.AddComponent<CutawayVisual>();
            cut.Init(new Bounds(new Vector3(c.x, height * 0.5f, c.y), new Vector3(area.Width, height, area.Depth)), height, cutHeight);
        }
    }
}
