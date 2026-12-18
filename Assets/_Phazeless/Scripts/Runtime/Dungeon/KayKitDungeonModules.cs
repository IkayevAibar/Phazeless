using System.Collections.Generic;
using Phazeless.Looks;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// The dungeon in the KayKit «Dungeon Remastered» models (CC0): stone tiles, brick walls,
    /// pillars, a gate for a door, torches and banners on the walls and a few things in the
    /// rooms' corners. Only looks, as every <see cref="IDungeonModules"/>: the colliders are the
    /// builder's, and nothing here has one. Every model is stretched to the box the layout gives
    /// the piece. What varies (which tile, which corner has a barrel) is decided from the layout and
    /// the piece's place, never from a random generator, so every peer sees the same floor.
    /// The way down stays the primitives' (<see cref="PrimitiveDungeonModules"/>): it is a signal.
    /// </summary>
    public sealed class KayKitDungeonModules : IDungeonModules
    {
        const string P = KayKit.Dungeon;
        /// <summary>The packs' tiles are 2 m, walls 4 m long, 4 m high and 1 m thick; their tops (tiles) or bottoms (walls) at y = 0 of the model.</summary>
        const float Tile = 2f, WallModel = 4f, TileTop = 0.05f;

        readonly PrimitiveDungeonModules _primitive = new PrimitiveDungeonModules();
        DungeonLayout _layout;
        List<HazardLayout> _hazards;
        Material _stone, _dim, _fire;
        readonly bool _dark = Look.DarkOn;

        /// <summary>The pack's stone, a little darker and warmer: a dungeon, not a bathroom.</summary>
        Material Stone => _stone != null ? _stone : (_stone = KayKit.Material(P, KayKit.DungeonTexture, new Color(0.86f, 0.82f, 0.78f), KayKit.Surface.Stone));
        /// <summary>The corridors: the same stone, darker.</summary>
        Material Dim => _dim != null ? _dim : (_dim = KayKit.Material(P, KayKit.DungeonTexture, new Color(0.66f, 0.64f, 0.63f), KayKit.Surface.Shade));
        /// <summary>A torch in the dark look: its flame glows.</summary>
        Material Fire => _fire != null ? _fire : (_fire = KayKit.Material(P, KayKit.DungeonTexture, Color.white, KayKit.Surface.Fire));

        /// <summary>
        /// The dark look's real surfaces (<see cref="PolyHaven"/>, CC0) on the KayKit pieces; in any
        /// other look, or where they are missing, the KayKit material in the second argument.
        /// </summary>
        Material Real(PolyHaven.Use use, Material otherwise) =>
            _dark ? PolyHaven.For(use, use == PolyHaven.Use.Wood || use == PolyHaven.Use.LooseWood || use == PolyHaven.Use.Torch ? KayKit.Atlas(P, KayKit.DungeonTexture) : null) ?? otherwise : otherwise;
        Material WallStone => Real(PolyHaven.Use.Wall, Stone);
        /// <summary>The dark look has the modular dungeon set (walls, portcullis, sconces, posts, alcoves).</summary>
        bool Set => _dark && DungeonSet.Present;
        Material Wood => Real(PolyHaven.Use.Wood, Stone);

        public void Begin(DungeonLayout layout)
        {
            _layout = layout;
            _hazards = DungeonHazards.Make(layout);
        }

        /// <summary>A number from 0 to 1 that only depends on where something is and what it is.</summary>
        static float Roll(float x, float z, int salt)
        {
            unchecked
            {
                uint h = (uint)Mathf.RoundToInt(x * 8f) * 73856093u ^ (uint)Mathf.RoundToInt(z * 8f) * 19349663u ^ (uint)salt * 83492791u;
                h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15;
                return (h & 0xffffff) / (float)0x1000000;
            }
        }

        static GameObject Pivot(Transform parent, string name, Vector2 at)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(at.x, 0f, at.y);
            return go;
        }

        GameObject Put(Transform parent, string model, Vector3 localAt, Vector3 scale, float yaw = 0f, Material mat = null)
        {
            var holder = new GameObject(model);
            holder.transform.SetParent(parent, false);
            holder.transform.localPosition = localAt;
            holder.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
            holder.transform.localScale = scale;
            KayKit.Spawn(P, model, mat ?? Stone, holder.transform);
            return holder;
        }

        public GameObject Floor(Transform parent, Box2 area, int room)
        {
            var pivot = Pivot(parent, room < 0 ? "Corridor Floor" : "Floor", area.Center);
            int nx = Mathf.Max(1, Mathf.CeilToInt(area.Width / Tile - 0.01f)), nz = Mathf.Max(1, Mathf.CeilToInt(area.Depth / Tile - 0.01f));
            float sx = area.Width / nx, sz = area.Depth / nz;
            var real = _dark ? PolyHaven.For(room < 0 ? PolyHaven.Use.CorridorFloor : PolyHaven.Use.Floor) : null;
            if (real != null)
            {
                // The dark look: flat slabs of real cobbles, a tile's size each (a light lights at
                // most 8 objects' worth: no room-sized slab), the top at the collider's (corridors
                // a hair lower where they meet a room). The pack's tiles would show their own
                // chamfered joints through the cobbles.
                for (int i = 0; i < nx; i++)
                    for (int j = 0; j < nz; j++)
                    {
                        float x = area.MinX + (i + 0.5f) * sx, z = area.MinZ + (j + 0.5f) * sz;
                        var slab = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        slab.name = "Slab";
                        Object.DestroyImmediate(slab.GetComponent<Collider>());
                        slab.transform.SetParent(pivot.transform, false);
                        slab.transform.localPosition = new Vector3(x - area.Center.x, -0.1f - (room < 0 ? 0.004f : 0f), z - area.Center.y);
                        slab.transform.localScale = new Vector3(sx, 0.2f, sz);
                        slab.GetComponent<Renderer>().sharedMaterial = real;
                    }
                return pivot;
            }
            var mat = room < 0 ? Dim : Stone;
            for (int i = 0; i < nx; i++)
                for (int j = 0; j < nz; j++)
                {
                    float x = area.MinX + (i + 0.5f) * sx, z = area.MinZ + (j + 0.5f) * sz;
                    float r = Roll(x, z, 11);
                    // Mostly plain; some broken, a few with weeds. The decorated tile has things on it, so not on a corridor.
                    string model = r < 0.08f ? "floor_tile_small_broken_A" : r < 0.15f ? "floor_tile_small_broken_B"
                        : r < 0.19f ? (_dark ? "floor_tile_small_broken_A" : "floor_tile_small_weeds_A") : r < 0.205f && room >= 0 ? "floor_tile_small_decorated" : "floor_tile_small";
                    float yaw = 90f * Mathf.FloorToInt(Roll(x, z, 12) * 4f);
                    bool turned = Mathf.RoundToInt(yaw / 90f) % 2 == 1;
                    // A tile's top a hair below the floor's collider top at the joints of rooms and corridors.
                    var scale = new Vector3((turned ? sz : sx) / Tile, 1f, (turned ? sx : sz) / Tile);
                    Put(pivot.transform, model, new Vector3(x - area.Center.x, -TileTop - (room < 0 ? 0.004f : 0f), z - area.Center.y), scale, yaw, mat);
                }
            return pivot;
        }

        public GameObject Wall(Transform parent, Solid wall, float height)
        {
            var a = wall.Area;
            var pivot = Pivot(parent, wall.Kind == SolidKind.InnerWall ? "Inner Wall" : "Wall", a.Center);
            bool alongX = a.Width >= a.Depth;
            float length = alongX ? a.Width : a.Depth, thick = alongX ? a.Depth : a.Width;
            // Where two walls meet both cover the corner: the ones along x stand a centimetre out
            // and up, so that no two faces lie in one plane and flicker.
            if (alongX) { length += 0.02f; thick += 0.02f; }
            float h = height + (alongX ? 0.01f : 0f);
            int n = Mathf.Max(1, Mathf.RoundToInt(length / WallModel));
            float piece = length / n;
            // The dark look: plain blocks of real brick, a wall model's length each (the pack's
            // wall has chunky moulded bricks that fight the real ones).
            var brick = _dark ? PolyHaven.For(PolyHaven.Use.Wall) : null;
            // With the modular set: its wall pieces (a carved face, about 2 m long), two back to
            // back so both sides of the wall have one, and a brick cap over the top between them.
            int setPieces = Set ? Mathf.Max(1, Mathf.RoundToInt(length / DungeonSet.WallSize.x)) : 0;
            if (setPieces > 0 && WallFaces(pivot.transform, alongX, length, thick, h, setPieces, brick))
            {
                if (wall.Kind == SolidKind.Wall && wall.Room >= 0) Hang(pivot.transform, wall, height);
                return pivot;
            }
            for (int k = 0; k < n; k++)
            {
                float along = -length * 0.5f + (k + 0.5f) * piece;
                var at = alongX ? new Vector3(along, 0f, 0f) : new Vector3(0f, 0f, along);
                if (brick != null)
                {
                    var block = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    block.name = "Brick";
                    Object.DestroyImmediate(block.GetComponent<Collider>());
                    block.transform.SetParent(pivot.transform, false);
                    block.transform.localPosition = at + new Vector3(0f, h * 0.5f, 0f);
                    block.transform.localScale = alongX ? new Vector3(piece, h, thick) : new Vector3(thick, h, piece);
                    block.GetComponent<Renderer>().sharedMaterial = brick;
                    continue;
                }
                var world = new Vector2(a.Center.x + at.x, a.Center.y + at.z);
                string model = Roll(world.x, world.y, 21) < 0.18f ? "wall_cracked" : "wall";
                Put(pivot.transform, model, at, new Vector3(piece / WallModel, h / WallModel, thick), alongX ? 0f : 90f, WallStone);
            }
            if (wall.Kind == SolidKind.Wall && wall.Room >= 0) Hang(pivot.transform, wall, height);
            return pivot;
        }

        /// <summary>
        /// The set's wall faces along a wall's length: <paramref name="count"/> pieces on each side,
        /// their fronts outwards, each half the wall's thickness deep, and a cap on top. False if the
        /// set could not be had (nothing is left behind).
        /// </summary>
        bool WallFaces(Transform pivot, bool alongX, float length, float thick, float h, int count, Material cap)
        {
            float piece = length / count;
            var size = new Vector3(piece, h, thick * 0.5f);
            var made = new List<GameObject>();
            for (int k = 0; k < count; k++)
            {
                float along = -length * 0.5f + (k + 0.5f) * piece;
                for (int side = -1; side <= 1; side += 2)
                {
                    // Front outwards: +z for side +1 along x; turned 90 degrees for walls along z.
                    var at = alongX ? new Vector3(along, 0f, side * thick * 0.25f) : new Vector3(side * thick * 0.25f, 0f, along);
                    float yaw = alongX ? (side > 0 ? 0f : 180f) : (side > 0 ? 90f : 270f);
                    var face = DungeonSet.Fit(DungeonSet.Wall, pivot, at, size, DungeonSet.WallSize, yaw);
                    if (face == null)
                    {
                        foreach (var m in made) Object.Destroy(m);
                        return false;
                    }
                    made.Add(face);
                }
            }
            if (cap != null)
            {
                var top = GameObject.CreatePrimitive(PrimitiveType.Cube);
                top.name = "Cap";
                Object.DestroyImmediate(top.GetComponent<Collider>());
                top.transform.SetParent(pivot, false);
                top.transform.localPosition = new Vector3(0f, h - 0.03f, 0f);
                top.transform.localScale = alongX ? new Vector3(length, 0.06f, thick * 0.98f) : new Vector3(thick * 0.98f, 0.06f, length);
                top.GetComponent<Renderer>().sharedMaterial = cap;
            }
            return true;
        }

        /// <summary>A torch or a banner on the room's side of an outer wall, here and there, never over a doorway.</summary>
        void Hang(Transform pivot, Solid wall, float height)
        {
            if (_layout == null || wall.Room >= _layout.Rooms.Count) return;
            var inside = _layout.Rooms[wall.Room].Interior;
            var a = wall.Area;
            bool alongX = a.Width >= a.Depth;
            // Which way the room is from the wall.
            Vector2 normal = alongX ? new Vector2(0f, a.Center.y < inside.Center.y ? 1f : -1f) : new Vector2(a.Center.x < inside.Center.x ? 1f : -1f, 0f);
            float face = 0.5f * (alongX ? a.Depth : a.Width);
            // Only along the part that faces the room.
            float from = alongX ? Mathf.Max(a.MinX, inside.MinX) : Mathf.Max(a.MinZ, inside.MinZ);
            float to = alongX ? Mathf.Min(a.MaxX, inside.MaxX) : Mathf.Min(a.MaxZ, inside.MaxZ);
            if (to - from < 2.5f) return;
            int slots = Mathf.FloorToInt((to - from) / 3.5f);
            for (int s = 0; s < slots; s++)
            {
                float t = from + (to - from) * (s + 0.5f) / slots;
                var spot = alongX ? new Vector2(t, a.Center.y) : new Vector2(a.Center.x, t);
                if (NearDoor(spot, 2.4f)) continue;
                float r = Roll(spot.x, spot.y, 31);
                // The dark look: torches are its light, so more of them, and fewer banners.
                if (_dark) r = r < 0.5f ? r * 0.6f : r;
                if (r > 0.55f) continue;
                var local = new Vector3(spot.x - a.Center.x + normal.x * face, 0f, spot.y - a.Center.y + normal.y * face);
                float yaw = Mathf.Atan2(normal.x, normal.y) * Mathf.Rad2Deg;
                if (r < 0.3f && Set && SetTorch(pivot, local, normal)) { }
                else if (r < 0.3f)
                {
                    var torch = Put(pivot, "torch_mounted", local + new Vector3(0f, 1.35f, 0f), Vector3.one * 0.9f, yaw, _dark ? Real(PolyHaven.Use.Torch, Fire) : null);
                    if (_dark)
                    {
                        DarkAtmosphere.NoShadows(torch);
                        DarkAtmosphere.Torch(pivot, local + new Vector3(normal.x * 0.75f, 2.15f, normal.y * 0.75f));
                    }
                }
                else if (Set && Roll(spot.x, spot.y, 33) < 0.6f && SetAlcove(pivot, local, normal)) { }
                else
                {
                    string[] banners = _dark ? new[] { "banner_brown", "banner_thin_red", "banner_brown" }
                        : new[] { "banner_red", "banner_patternA_red", "banner_shield_red", "banner_thin_red", "banner_brown" };
                    var banner = banners[Mathf.Min(banners.Length - 1, Mathf.FloorToInt(Roll(spot.x, spot.y, 32) * banners.Length))];
                    // Its back is 0.38 m in front of its pivot, its top 3.7 m up: hung from under the wall's top.
                    float sc = 0.55f;
                    Put(pivot, banner, local - new Vector3(normal.x, 0f, normal.y) * (0.36f * sc), Vector3.one * sc, yaw)
                        .transform.localPosition += new Vector3(0f, height - 0.12f - 3.73f * sc, 0f);
                }
            }
        }

        /// <summary>
        /// The set's wall sconce (an iron ring on a bracket, the bracket on the wall) with a flame
        /// in it, and the torch's light where it always was.
        /// </summary>
        bool SetTorch(Transform pivot, Vector3 local, Vector2 normal)
        {
            // The sconce's bracket is its +z end: turned to the wall.
            float yaw = Mathf.Atan2(-normal.x, -normal.y) * Mathf.Rad2Deg;
            var n3 = new Vector3(normal.x, 0f, normal.y);
            var sconce = DungeonSet.Fit(DungeonSet.Torch, pivot, local + n3 * 0.34f + new Vector3(0f, 1.55f, 0f), Vector3.one, Vector3.one, yaw);
            if (sconce == null) return false;
            DarkAtmosphere.NoShadows(sconce);
            var flame = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Object.DestroyImmediate(flame.GetComponent<Collider>());
            flame.name = "Flame";
            flame.transform.SetParent(sconce.transform, false);
            flame.transform.localPosition = new Vector3(0f, 0.52f, -0.12f);
            flame.transform.localScale = new Vector3(0.16f, 0.3f, 0.16f);
            var r = flame.GetComponent<Renderer>();
            r.sharedMaterial = Flame;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            DarkAtmosphere.Torch(pivot, local + new Vector3(normal.x * 0.75f, 2.15f, normal.y * 0.75f));
            return true;
        }

        /// <summary>The set's alcove on the wall, its front to the room, with candles on its sill and their small light.</summary>
        bool SetAlcove(Transform pivot, Vector3 local, Vector2 normal)
        {
            float yaw = Mathf.Atan2(normal.x, normal.y) * Mathf.Rad2Deg;
            var n3 = new Vector3(normal.x, 0f, normal.y);
            var alcove = DungeonSet.Fit(DungeonSet.Alcove, pivot, local + n3 * (DungeonSet.AlcoveSize.z * 0.5f), DungeonSet.AlcoveSize, DungeonSet.AlcoveSize, yaw);
            if (alcove == null) return false;
            var candles = DungeonSet.Fit(DungeonSet.Candle, alcove.transform, new Vector3(0f, CandleSill, 0.08f), new Vector3(0.6f, 0.26f, 0.14f), new Vector3(0.756f, 0.259f, 0.173f));
            var l = new GameObject("Candle Light").AddComponent<Light>();
            l.transform.SetParent(pivot, false);
            l.transform.localPosition = local + n3 * 0.45f + new Vector3(0f, CandleSill + 0.35f, 0f);
            l.type = LightType.Point;
            l.color = DarkAtmosphere.FireColor;
            l.intensity = 0.7f;
            l.range = 2.6f;
            l.shadows = LightShadows.None;
            return true;
        }

        /// <summary>Metres: the ledge under the alcove's arch, where its candles stand.</summary>
        const float CandleSill = 1.42f;

        Material _flame;
        /// <summary>A sconce's flame (the grim shader's flame glow).</summary>
        Material Flame => _flame != null ? _flame : (_flame = KayKit.Plain(new Color(1f, 0.6f, 0.2f), KayKit.Surface.Fire));

        bool NearDoor(Vector2 p, float within)
        {
            foreach (var d in _layout.Doors)
                if (d.Leaf.DistanceTo(p) < within) return true;
            return false;
        }

        public GameObject Pillar(Transform parent, Solid pillar, float height)
        {
            var a = pillar.Area;
            var pivot = Pivot(parent, "Pillar", a.Center);
            // With the set: a square stone pillar, a wall face on each side (their edge pilasters
            // make its corners) and a cap. (The set's own post is a slim timber: on the door posts.)
            if (Set && PillarFaces(pivot.transform, a.Width, a.Depth, height + 0.01f)) return pivot;
            Put(pivot.transform, "pillar", Vector3.zero, new Vector3(a.Width / 1.5f, (height + 0.01f) / WallModel, a.Depth / 1.5f), 0f, WallStone);
            return pivot;
        }

        /// <summary>Four of the set's wall faces round a pillar's box, fronts outwards, and a cap. False (nothing left) if the set cannot be had.</summary>
        bool PillarFaces(Transform pivot, float width, float depth, float h)
        {
            const float skin = 0.12f;
            var made = new List<GameObject>();
            for (int i = 0; i < 4; i++)
            {
                bool alongX = i < 2;
                float side = i % 2 == 0 ? 1f : -1f;
                var at = alongX ? new Vector3(0f, 0f, side * (depth * 0.5f - skin * 0.5f)) : new Vector3(side * (width * 0.5f - skin * 0.5f), 0f, 0f);
                float yaw = alongX ? (side > 0 ? 0f : 180f) : (side > 0 ? 90f : 270f);
                var face = DungeonSet.Fit(DungeonSet.Wall, pivot, at, new Vector3(alongX ? width : depth, h, skin), DungeonSet.WallSize, yaw);
                if (face == null)
                {
                    foreach (var m in made) Object.Destroy(m);
                    return false;
                }
                made.Add(face);
            }
            var cap = PolyHaven.For(PolyHaven.Use.Wall);
            if (cap != null)
            {
                var top = GameObject.CreatePrimitive(PrimitiveType.Cube);
                top.name = "Cap";
                Object.DestroyImmediate(top.GetComponent<Collider>());
                top.transform.SetParent(pivot, false);
                top.transform.localPosition = new Vector3(0f, h - 0.03f, 0f);
                top.transform.localScale = new Vector3(width * 0.98f, 0.06f, depth * 0.98f);
                top.GetComponent<Renderer>().sharedMaterial = cap;
            }
            return true;
        }

        public GameObject DoorFrame(Transform parent, DoorLayout door, float height)
        {
            var root = new GameObject("Door Frame");
            root.transform.SetParent(parent, false);
            var leaf = door.Leaf;
            bool spansX = Directions.AlongZ(door.Direction);
            const float post = 0.6f, proud = 0.02f, off = post * 0.5f - proud;
            for (int side = -1; side <= 1; side += 2)
            {
                Vector2 at = spansX
                    ? new Vector2(side < 0 ? leaf.MinX - off : leaf.MaxX + off, leaf.Center.y)
                    : new Vector2(leaf.Center.x, side < 0 ? leaf.MinZ - off : leaf.MaxZ + off);
                var p = Pivot(root.transform, "Post", at);
                if (Set && DungeonSet.Fit(DungeonSet.Pillar, p.transform, Vector3.zero, new Vector3(post, height + 0.2f, post), DungeonSet.PillarSize) != null) { }
                else Put(p.transform, "pillar", Vector3.zero, new Vector3(post / 1.5f, (height + 0.2f) / WallModel, post / 1.5f), 0f, WallStone);
                var cut = p.AddComponent<CutawayVisual>();
                cut.Init(new Bounds(new Vector3(at.x, (height + 0.2f) * 0.5f, at.y), new Vector3(post, height + 0.2f, post)), height + 0.2f, PrimitiveDungeonModules.CutHeight + 0.1f);
            }
            return root;
        }

        public GameObject DoorLeaf(Transform parent, DoorLayout door, float height)
        {
            var pivot = Pivot(parent, "Door Leaf", door.Leaf.Center);
            var a = door.Leaf;
            bool spansX = Directions.AlongZ(door.Direction);
            float width = spansX ? a.Width : a.Depth, thick = spansX ? a.Depth : a.Width;
            // The dark look with the set: its portcullis (1 m wide as made), three side by side across
            // the 3 m doorway so the bars keep their spacing, stretched to its height.
            if (Set)
            {
                var holder = new GameObject(DungeonSet.Portcullis);
                holder.transform.SetParent(pivot.transform, false);
                holder.transform.localRotation = Quaternion.Euler(0f, spansX ? 0f : 90f, 0f);
                int bays = Mathf.Max(1, Mathf.RoundToInt(width / DungeonSet.PortcullisSize.x));
                bool ok = true;
                for (int b = 0; b < bays && ok; b++)
                    ok = DungeonSet.Fit(DungeonSet.Portcullis, holder.transform, new Vector3(-width * 0.5f + (b + 0.5f) * width / bays, 0f, 0f),
                        new Vector3(width / bays, height, Mathf.Min(thick, DungeonSet.PortcullisSize.z * 1.5f)), DungeonSet.PortcullisSize) != null;
                if (ok) return pivot;
                Object.Destroy(holder);
            }
            // The dark look: Poly Haven's iron gate (2.95 m wide, 2.92 m high, a few centimetres
            // thick) stretched to the doorway, a little thicker so it reads from above.
            if (_dark && PolyHaven.Present)
            {
                var holder = new GameObject(PolyHaven.Gate);
                holder.transform.SetParent(pivot.transform, false);
                holder.transform.localRotation = Quaternion.Euler(0f, spansX ? 0f : 90f, 0f);
                holder.transform.localScale = new Vector3(width / 2.95f, height / 2.92f, Mathf.Clamp(thick / 0.1f, 1f, 2.5f));
                if (PolyHaven.Spawn(PolyHaven.Gate, holder.transform) != null) return pivot;
                Object.Destroy(holder);
            }
            // A barred gate that sinks into the floor: the pack's gated wall, cut to the doorway.
            Put(pivot.transform, "wall_gated", Vector3.zero, new Vector3(width / WallModel, height / WallModel, thick), spansX ? 0f : 90f);
            return pivot;
        }

        /// <summary>A pushable crate: the pack's box (in the dark look in real planks and iron, projected from the box so they stay on it when it is kicked).</summary>
        public GameObject Crate(Transform parent, float size) =>
            Put(parent, "box_small", new Vector3(0f, -size * 0.5f, 0f), Vector3.one * size, 0f, Real(PolyHaven.Use.LooseWood, Stone));

        public GameObject RoomLight(Transform parent, RoomLayout room)
        {
            var go = _primitive.RoomLight(parent, room);
            var light = go.GetComponent<Light>();
            // Torchlight rather than daylight.
            light.color = new Color(1f, 0.82f, 0.62f);
            light.intensity = 1.8f;
            if (_dark)
            {
                // Only what the torches throw about the room: dim, warm, falling off before the walls.
                light.color = new Color(1f, 0.7f, 0.45f);
                light.intensity = 0.38f;
                light.range *= 0.75f;
                light.transform.position += Vector3.down * 1.5f;
            }
            if (_layout != null) Furnish(go.transform, room);
            return go;
        }

        /// <summary>Barrels, crates, rubble and candles in the room's corners that are out of everybody's way.</summary>
        void Furnish(Transform parent, RoomLayout room)
        {
            var props = new GameObject("Props");
            props.transform.SetParent(parent, false);
            props.transform.position = Vector3.zero;
            var r = room.Interior;
            var corners = new[] { new Vector2(r.MinX, r.MinZ), new Vector2(r.MaxX, r.MinZ), new Vector2(r.MaxX, r.MaxZ), new Vector2(r.MinX, r.MaxZ) };
            string[] kinds = { "barrel_small", "barrel_small_stack", "box_stacked", "crates_stacked", "keg", "rubble_half", "candle_triple", "barrel_large" };
            float[] scales = { 0.55f, 0.45f, 0.28f, 0.42f, 0.4f, 0.24f, 0.7f, 0.45f };
            for (int c = 0; c < 4; c++)
            {
                var corner = corners[c];
                var into = new Vector2(corner.x == r.MinX ? 1f : -1f, corner.y == r.MinZ ? 1f : -1f);
                var spot = corner + into * 0.55f;
                if (Roll(spot.x, spot.y, 41) > 0.6f || !Free(room, spot)) continue;
                int k = Mathf.Min(kinds.Length - 1, Mathf.FloorToInt(Roll(spot.x, spot.y, 42) * kinds.Length));
                float yaw = Roll(spot.x, spot.y, 43) * 360f;
                if (_dark && PolyHaven.Present) DarkProp(props.transform, spot, yaw, Roll(spot.x, spot.y, 42));
                else Put(props.transform, kinds[k], new Vector3(spot.x, 0f, spot.y), Vector3.one * scales[k], yaw);
                // Sometimes a second thing beside it, along the longer wall.
                if (Roll(spot.x, spot.y, 44) < 0.45f)
                {
                    var beside = spot + (r.Width > r.Depth ? new Vector2(into.x, 0f) : new Vector2(0f, into.y)) * 0.75f;
                    if (Free(room, beside)) Put(props.transform, "barrel_small", new Vector3(beside.x, 0f, beside.y), Vector3.one * 0.5f, yaw * 1.7f, _dark ? Wood : null);
                }
            }
        }

        /// <summary>
        /// The dark look's thing in a corner (<paramref name="roll"/> picks it): Poly Haven crates,
        /// a stone fire pit with embers, a lantern, the iron drum, or the pack's barrels and keg in
        /// real wood and iron; rubble in cobbles, candles as they are. No collider, as every prop here.
        /// </summary>
        void DarkProp(Transform parent, Vector2 spot, float yaw, float roll)
        {
            var at = new Vector3(spot.x, 0f, spot.y);
            GameObject Prop(string model, float scale, float turn)
            {
                var holder = new GameObject(model);
                holder.transform.SetParent(parent, false);
                holder.transform.localPosition = at;
                holder.transform.localRotation = Quaternion.Euler(0f, turn, 0f);
                holder.transform.localScale = Vector3.one * scale;
                PolyHaven.Spawn(model, holder.transform, model == PolyHaven.Drum ? PolyHaven.For(PolyHaven.Use.Iron) : null);
                return holder;
            }
            if (roll < 0.14f) Put(parent, "barrel_small", at, Vector3.one * 0.55f, yaw, Wood);
            else if (roll < 0.24f) Put(parent, "barrel_small_stack", at, Vector3.one * 0.45f, yaw, Wood);
            else if (roll < 0.36f) Prop(PolyHaven.Crate, 1f, yaw);
            else if (roll < 0.48f)
            {
                // Two crates, the upper one turned a little.
                Prop(PolyHaven.Crate, 1f, yaw);
                Prop(PolyHaven.Crate, 0.92f, yaw + 12f + 20f * roll).transform.localPosition += new Vector3(0f, 0.325f, 0f);
            }
            else if (roll < 0.56f) Put(parent, "keg", at, Vector3.one * 0.4f, yaw, Wood);
            else if (roll < 0.64f) Put(parent, "rubble_half", at, Vector3.one * 0.24f, yaw, PolyHaven.For(PolyHaven.Use.Rubble));
            else if (roll < 0.72f)
            {
                // A fire pit (1.45 m across as scanned) with embers in it and their light.
                var pit = Prop(PolyHaven.FirePit, 0.55f, yaw);
                pit.transform.localPosition += new Vector3(0f, 0.1f, 0f);
                var embers = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Object.DestroyImmediate(embers.GetComponent<Collider>());
                embers.name = "Embers";
                embers.transform.SetParent(parent, false);
                embers.transform.localPosition = at + new Vector3(0f, 0.03f, 0f);
                embers.transform.localScale = new Vector3(0.5f, 0.1f, 0.5f);
                embers.GetComponent<Renderer>().sharedMaterial = Embers;
                embers.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                DarkAtmosphere.Torch(parent, at + new Vector3(0f, 0.6f, 0f), 1.5f, 4.5f);
            }
            else if (roll < 0.82f)
            {
                // A lantern on the floor, lit: a small light of its own, no shadows.
                Prop(PolyHaven.Lantern, 1.3f, yaw);
                var l = new GameObject("Lantern Light").AddComponent<Light>();
                l.transform.SetParent(parent, false);
                l.transform.localPosition = at + new Vector3(0f, 0.3f, 0f);
                l.type = LightType.Point;
                l.color = DarkAtmosphere.FireColor;
                l.intensity = 1f;
                l.range = 3f;
                l.shadows = LightShadows.None;
            }
            else if (roll < 0.9f) Prop(PolyHaven.Drum, 1f, yaw);
            else Put(parent, "candle_triple", at, Vector3.one * 0.7f, yaw);
        }

        Material _embers;
        /// <summary>Glowing coals (the grim shader's flame glow).</summary>
        Material Embers => _embers != null ? _embers : (_embers = KayKit.Plain(new Color(1f, 0.45f, 0.12f), KayKit.Surface.Fire));

        /// <summary>No collider stops anybody here: only where nobody needs to go or stand.</summary>
        bool Free(RoomLayout room, Vector2 p)
        {
            const float clear = 1.8f;
            if (NearDoor(p, 2.8f)) return false;
            foreach (var d in _layout.Doors) if (Vector2.Distance(d.InFrontOf, p) < 2.8f) return false;
            foreach (var c in room.Crates) if (Vector2.Distance(c.Position, p) < c.Size + 1f) return false;
            foreach (var e in room.EnemySpawns) if (Vector2.Distance(e, p) < clear) return false;
            foreach (var s in _layout.PlayerStarts) if (Vector2.Distance(s, p) < clear) return false;
            if (Vector2.Distance(_layout.Exit, p) < DungeonLayout.ExitRadius + 2f) return false;
            foreach (var s in _layout.Solids)
                if (s.Kind != SolidKind.Wall && s.Area.Inflated(0.6f).Contains(p)) return false;
            if (_hazards != null)
                foreach (var h in _hazards) if (h.Area.Inflated(1f).Contains(p)) return false;
            var altar = RunRewards.AltarPosition(_layout, null, room.Index);
            if (Vector2.Distance(new Vector2(altar.x, altar.z), p) < 2.5f) return false;
            return true;
        }

        public GameObject Exit(Transform parent, Vector2 at, float radius) => _primitive.Exit(parent, at, radius);
        public void SetExitActive(GameObject exit, bool active) => _primitive.SetExitActive(exit, active);
    }
}
