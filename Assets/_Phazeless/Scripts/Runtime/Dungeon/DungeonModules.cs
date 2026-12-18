using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// The look of a dungeon: what each piece of a layout is shown as. Only looks: every
    /// collider and body is made by <see cref="DungeonBuilder"/> from the layout itself, so a
    /// set of models can take the place of <see cref="PrimitiveDungeonModules"/> without
    /// changing how anything collides (any collider a module leaves on its visuals is removed).
    ///
    /// Every method makes the visual of one piece under <paramref name="parent"/> and returns
    /// it. A piece that stands up from the floor (wall, pillar, door leaf) is returned with its
    /// pivot on the floor at the piece's middle (local y = 0 is the floor), so that the top-down
    /// camera's cutaway (<see cref="CutawayVisual"/>) can lower it by scaling it.
    /// </summary>
    public interface IDungeonModules
    {
        /// <summary>Called first, with the whole layout, before any piece is made (for looks that depend on what is around a piece).</summary>
        void Begin(DungeonLayout layout) { }
        /// <summary>The floor of a room (<paramref name="room"/> >= 0) or a corridor (-1), its top at y = 0.</summary>
        GameObject Floor(Transform parent, Box2 area, int room);
        GameObject Wall(Transform parent, Solid wall, float height);
        GameObject Pillar(Transform parent, Solid pillar, float height);
        /// <summary>Posts either side of a doorway (only looks: they stand in the walls).</summary>
        GameObject DoorFrame(Transform parent, DoorLayout door, float height);
        /// <summary>The leaf that closes a doorway. Pivot on the floor at its middle.</summary>
        GameObject DoorLeaf(Transform parent, DoorLayout door, float height);
        /// <summary>A loose crate's look, centred on <paramref name="parent"/> (which is the crate's body), edge <paramref name="size"/>.</summary>
        GameObject Crate(Transform parent, float size);
        GameObject RoomLight(Transform parent, RoomLayout room);
        /// <summary>The way down to the next floor. <see cref="SetExitActive"/> shows whether it can be used yet.</summary>
        GameObject Exit(Transform parent, Vector2 at, float radius);
        void SetExitActive(GameObject exit, bool active);
    }

    /// <summary>The dungeon made of Unity primitives, tinted with <see cref="RuntimeMaterials"/>.</summary>
    public sealed class PrimitiveDungeonModules : IDungeonModules
    {
        public static readonly Color FloorColor = new Color(0.40f, 0.38f, 0.35f);
        public static readonly Color FloorColorAlt = new Color(0.36f, 0.35f, 0.33f);
        public static readonly Color CorridorColor = new Color(0.30f, 0.29f, 0.28f);
        public static readonly Color WallColor = new Color(0.24f, 0.23f, 0.25f);
        public static readonly Color WallTopColor = new Color(0.55f, 0.53f, 0.50f);
        public static readonly Color PillarColor = new Color(0.30f, 0.28f, 0.30f);
        public static readonly Color FrameColor = new Color(0.16f, 0.14f, 0.13f);
        public static readonly Color DoorColor = new Color(0.50f, 0.20f, 0.10f);
        public static readonly Color CrateColor = new Color(0.55f, 0.40f, 0.24f);
        public static readonly Color ExitIdleColor = new Color(0.10f, 0.10f, 0.12f);
        public static readonly Color ExitActiveColor = new Color(0.25f, 0.75f, 0.85f);
        public static readonly Color ExitRimColor = new Color(0.45f, 0.42f, 0.38f);

        /// <summary>Metres a wall is lowered to when it hides somebody from the camera.</summary>
        public const float CutHeight = 0.45f;
        /// <summary>A cut-away door stays higher than a wall, so a closed door still reads as one.</summary>
        public const float DoorCutHeight = 1.0f;

        Material _floor, _floorAlt, _corridor, _wall, _wallTop, _pillar, _frame, _door, _crate, _exitIdle, _exitActive, _exitRim;

        Material M(ref Material slot, Color c) => slot != null ? slot : (slot = RuntimeMaterials.Create(c));

        static GameObject Cube(Transform parent, string name, Vector3 localCentre, Vector3 size, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            // Looks only: the builder makes the colliders. Removed at once, not at the end of the frame.
            Object.DestroyImmediate(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localCentre;
            go.transform.localScale = size;
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go;
        }

        static GameObject Pivot(Transform parent, string name, Vector2 at)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(at.x, 0f, at.y);
            return go;
        }

        public GameObject Floor(Transform parent, Box2 area, int room)
        {
            var mat = room < 0 ? M(ref _corridor, CorridorColor) : room % 2 == 0 ? M(ref _floor, FloorColor) : M(ref _floorAlt, FloorColorAlt);
            var pivot = Pivot(parent, room < 0 ? "Corridor Floor" : "Floor", area.Center);
            Cube(pivot.transform, "Slab", new Vector3(0f, -0.25f, 0f), new Vector3(area.Width, 0.5f, area.Depth), mat);
            return pivot;
        }

        public GameObject Wall(Transform parent, Solid wall, float height)
        {
            var pivot = Pivot(parent, wall.Kind == SolidKind.InnerWall ? "Inner Wall" : "Wall", wall.Area.Center);
            var a = wall.Area;
            Cube(pivot.transform, "Body", new Vector3(0f, height * 0.5f, 0f), new Vector3(a.Width, height, a.Depth), M(ref _wall, WallColor));
            // (Exactly as wide as the wall: caps that stuck out lay over each other where two walls meet, and flickered.)
            // A light cap: from above, the walls read as lines around the dark floor... and a cut-away wall still shows where it is.
            Cube(pivot.transform, "Cap", new Vector3(0f, height + 0.02f, 0f), new Vector3(a.Width, 0.04f, a.Depth), M(ref _wallTop, WallTopColor));
            return pivot;
        }

        public GameObject Pillar(Transform parent, Solid pillar, float height)
        {
            var pivot = Pivot(parent, "Pillar", pillar.Area.Center);
            var a = pillar.Area;
            Cube(pivot.transform, "Body", new Vector3(0f, height * 0.5f, 0f), new Vector3(a.Width, height, a.Depth), M(ref _pillar, PillarColor));
            Cube(pivot.transform, "Cap", new Vector3(0f, height + 0.02f, 0f), new Vector3(a.Width + 0.02f, 0.04f, a.Depth + 0.02f), M(ref _wallTop, WallTopColor));
            return pivot;
        }

        public GameObject DoorFrame(Transform parent, DoorLayout door, float height)
        {
            var root = new GameObject("Door Frame");
            root.transform.SetParent(parent, false);
            var leaf = door.Leaf;
            bool spansX = Directions.AlongZ(door.Direction);
            // It stands a little into the doorway: flush with the end of the wall, the two would flicker.
            const float post = 0.6f, proud = 0.02f, off = post * 0.5f - proud;
            for (int side = -1; side <= 1; side += 2)
            {
                Vector2 at = spansX
                    ? new Vector2(side < 0 ? leaf.MinX - off : leaf.MaxX + off, leaf.Center.y)
                    : new Vector2(leaf.Center.x, side < 0 ? leaf.MinZ - off : leaf.MaxZ + off);
                var p = Pivot(root.transform, "Post", at);
                Cube(p.transform, "Body", new Vector3(0f, (height + 0.2f) * 0.5f, 0f), new Vector3(post, height + 0.2f, post), M(ref _frame, FrameColor));
                var cut = p.AddComponent<CutawayVisual>();
                cut.Init(new Bounds(new Vector3(at.x, (height + 0.2f) * 0.5f, at.y), new Vector3(post, height + 0.2f, post)), height + 0.2f, CutHeight + 0.1f);
            }
            return root;
        }

        public GameObject DoorLeaf(Transform parent, DoorLayout door, float height)
        {
            var pivot = Pivot(parent, "Door Leaf", door.Leaf.Center);
            var a = door.Leaf;
            Cube(pivot.transform, "Body", new Vector3(0f, height * 0.5f, 0f), new Vector3(a.Width, height, a.Depth), M(ref _door, DoorColor));
            // Two dark bands across it: a door, not a piece of wall.
            bool spansX = Directions.AlongZ(door.Direction);
            for (int i = 0; i < 2; i++)
            {
                float y = height * (i == 0 ? 0.3f : 0.75f);
                var size = spansX ? new Vector3(a.Width - 0.1f, 0.15f, a.Depth + 0.04f) : new Vector3(a.Width + 0.04f, 0.15f, a.Depth - 0.1f);
                Cube(pivot.transform, "Band", new Vector3(0f, y, 0f), size, M(ref _frame, FrameColor));
            }
            Cube(pivot.transform, "Cap", new Vector3(0f, height + 0.02f, 0f), new Vector3(a.Width, 0.04f, a.Depth), M(ref _door, DoorColor));
            return pivot;
        }

        public GameObject Crate(Transform parent, float size) =>
            Cube(parent, "Crate Look", Vector3.zero, Vector3.one * size, M(ref _crate, CrateColor));

        public GameObject RoomLight(Transform parent, RoomLayout room)
        {
            var c = room.Interior.Center;
            var go = new GameObject("Room Light " + room.Index);
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(c.x, 5f, c.y);
            var light = go.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = new Color(1f, 0.85f, 0.65f);
            light.intensity = 1.6f;
            light.range = Mathf.Max(room.Interior.Width, room.Interior.Depth) * 0.8f + 4f;
            light.shadows = LightShadows.None;
            return go;
        }

        public GameObject Exit(Transform parent, Vector2 at, float radius)
        {
            var pivot = Pivot(parent, "Exit", at);
            float s = radius * 2f;
            Cube(pivot.transform, "Rim", new Vector3(0f, 0.02f, 0f), new Vector3(s + 0.4f, 0.04f, s + 0.4f), M(ref _exitRim, ExitRimColor));
            Cube(pivot.transform, "Well", new Vector3(0f, 0.03f, 0f), new Vector3(s, 0.04f, s), M(ref _exitIdle, ExitIdleColor));
            // Three steps going down into it, so it reads as a stair from above.
            for (int i = 0; i < 3; i++)
                Cube(pivot.transform, "Step", new Vector3(0f, 0.05f, -radius + 0.25f + i * 0.5f), new Vector3(s * 0.8f, 0.02f, 0.12f), M(ref _exitRim, ExitRimColor));
            var light = new GameObject("Exit Light").AddComponent<Light>();
            light.transform.SetParent(pivot.transform, false);
            light.transform.localPosition = new Vector3(0f, 1.5f, 0f);
            light.type = LightType.Point;
            light.color = ExitActiveColor;
            light.intensity = 2.5f;
            light.range = 5f;
            light.enabled = false;
            Phazeless.Looks.DarkAtmosphere.Signal(light);
            return pivot;
        }

        public void SetExitActive(GameObject exit, bool active)
        {
            if (exit == null) return;
            var well = exit.transform.Find("Well");
            if (well != null) well.GetComponent<Renderer>().sharedMaterial = active ? M(ref _exitActive, ExitActiveColor) : M(ref _exitIdle, ExitIdleColor);
            var light = exit.GetComponentInChildren<Light>(true);
            if (light != null) light.enabled = active;
        }
    }
}
