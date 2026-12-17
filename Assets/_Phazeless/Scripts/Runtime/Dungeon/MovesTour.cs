using System.Collections;
using System.Collections.Generic;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// -phazelessMovesTour dir: a built game photographs the new moves by itself in the first room of
    /// its floor (no enemies there; the tour brings its own skeleton, standing still) and quits: a
    /// dash, a kick into the wall, a kick onto a spike bed, a brazier kicked over, a plate of floor
    /// spikes going through its cycle. The player is driven by the tour's own intents (the devices
    /// are not read), through the same CharacterIntentDriver as a player's input.
    /// </summary>
    public sealed class MovesTour : MonoBehaviour
    {
        public string Dir;
        public DungeonBootstrap Boot;
        CharacterIntent _intent;
        bool _dash, _kick;

        sealed class Feed : MonoBehaviour
        {
            public MovesTour Tour;
            CharacterIntentDriver _driver;
            void Update()
            {
                if (_driver == null) _driver = GetComponent<CharacterIntentDriver>();
                var i = Tour._intent;
                i.Dash = Tour._dash;
                i.Kick = Tour._kick;
                Tour._dash = Tour._kick = false;
                _driver.Apply(in i, Time.deltaTime);
            }
        }

        static void Log(string m) => DungeonRun.Log("moves tour " + m);

        IEnumerator Start()
        {
            System.IO.Directory.CreateDirectory(Dir);
            Application.runInBackground = true;
            while (Boot == null || Boot.Run == null || Boot.Run.Layout == null || Boot.Player == null) yield return null;
            yield return new WaitForSeconds(1.5f);
            var run = Boot.Run;
            var player = Boot.Player;
            if (player.TryGetComponent<PlayerController>(out var pc)) pc.enabled = false;
            player.AddComponent<Feed>().Tour = this;
            var room = run.Layout.FirstRoom.Interior;
            var mid = room.Center;
            var floorY = 0f;

            // 1. The dash: standing in the middle, then a dash to the right.
            Put(player, new Vector3(mid.x - 2f, floorY, mid.y), Vector3.forward);
            Face(player, new Vector3(mid.x - 2f, 0f, mid.y + 6f));
            yield return new WaitForSeconds(1.2f);
            yield return Shot("1-dash-0-before");
            _intent.Move = new Vector2(1f, 0f);
            _dash = true;
            yield return new WaitForSeconds(0.1f);
            yield return Shot("1-dash-1-under-way");
            yield return new WaitForSeconds(0.5f);
            _intent.Move = Vector2.zero;
            yield return Shot("1-dash-2-after");

            // 2. A kick into the wall: a skeleton 1.1 m in front, the north wall a metre behind it.
            var skeleton = Skeleton("Tour Skeleton");
            var wallZ = room.MaxZ;
            yield return Kick(player, skeleton, new Vector3(mid.x, 0f, wallZ - 2.3f), new Vector3(mid.x, 0f, wallZ - 1.2f), "2-kick-wall");

            // 3. Onto a spike bed: one against the south wall, the skeleton in front of it.
            var bedArea = new Box2(mid.x - 1.2f, room.MinZ, mid.x + 1.2f, room.MinZ + HazardDefaults.BedDepth);
            Hazard.BuildAll(run.World, new List<HazardLayout> { new HazardLayout { Kind = HazardKind.SpikeBed, Room = 0, Area = bedArea } });
            Physics.SyncTransforms();
            var skeleton2 = Skeleton("Tour Skeleton 2");
            yield return Kick(player, skeleton2, new Vector3(mid.x, 0f, room.MinZ + 2.85f), new Vector3(mid.x, 0f, room.MinZ + 1.75f), "3-kick-spikes");

            // 4. A brazier, kicked over.
            var bz = new Vector2(room.MinX + 2.5f, mid.y);
            Hazard.BuildAll(run.World, new List<HazardLayout> { new HazardLayout { Kind = HazardKind.Brazier, Room = 0, Area = new Box2(bz.x - 0.3f, bz.y - 0.3f, bz.x + 0.3f, bz.y + 0.3f) } });
            Physics.SyncTransforms();
            Put(player, new Vector3(bz.x + 1.05f, 0f, bz.y), Vector3.left);
            Face(player, new Vector3(bz.x - 5f, 0f, bz.y));
            yield return new WaitForSeconds(1.5f);
            yield return Shot("4-brazier-0-before");
            _kick = true;
            yield return new WaitForSeconds(0.6f);
            yield return Shot("4-brazier-1-kicked");
            yield return new WaitForSeconds(1.5f);
            yield return Shot("4-brazier-2-fire");

            // 5. Floor spikes: the plate through its cycle.
            var plate = new Vector2(mid.x + 2.5f, mid.y - 2f);
            Hazard.BuildAll(run.World, new List<HazardLayout> { new HazardLayout { Kind = HazardKind.FloorSpikes, Room = 0, Area = new Box2(plate.x - 0.8f, plate.y - 0.8f, plate.x + 0.8f, plate.y + 0.8f) } });
            var spikes = (FloorSpikes)run.World.Hazards[run.World.Hazards.Count - 1];
            Put(player, new Vector3(plate.x - 1.8f, 0f, plate.y), Vector3.right);
            Face(player, new Vector3(plate.x + 5f, 0f, plate.y));
            foreach (var phase in new[] { FloorSpikes.Phase.Down, FloorSpikes.Phase.Warning, FloorSpikes.Phase.Up })
            {
                float waited = 0f;
                while (spikes.Now != phase && waited < 8f) { waited += Time.unscaledDeltaTime; yield return null; }
                yield return new WaitForSeconds(0.15f);
                yield return Shot("5-floor-spikes-" + (int)phase + "-" + phase.ToString().ToLowerInvariant());
            }
            Log("done");
            yield return new WaitForSeconds(0.5f);
            Application.Quit();
        }

        IEnumerator Kick(GameObject player, GameObject target, Vector3 from, Vector3 at, string name)
        {
            Put(target, at, Vector3.back);
            Put(player, from, (at - from).normalized);
            Face(player, at);
            yield return new WaitForSeconds(1.5f);
            yield return Shot(name + "-0-before");
            _kick = true;
            yield return new WaitForSeconds(0.17f);
            yield return Shot(name + "-1-foot");
            yield return new WaitForSeconds(0.25f);
            yield return Shot(name + "-2-flying");
            yield return new WaitForSeconds(0.8f);
            yield return Shot(name + "-3-after");
            var t = target.GetComponent<Thrown>();
            var h = target.GetComponent<Health>();
            Log($"{name}: slams {(t != null ? t.Slams : 0)} speed {(t != null ? t.LastSlamSpeed : 0f):F2} health {h.Current:F1}");
        }

        void Face(GameObject who, Vector3 point)
        {
            _intent.HasAim = true;
            _intent.AimPoint = point;
            var r = who.GetComponent<ActiveRagdoll>();
            var f = point - r.Pelvis.position;
            f.y = 0f;
            r.FacingDirection = f.normalized;
        }

        GameObject Skeleton(string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(Boot.Run.World.transform, false);
            var brain = SkeletonBuilder.Build(go, 3);
            brain.enabled = false; // it stands where it is put
            go.GetComponent<Health>().MaxHealth = 400f;
            return go;
        }

        /// <summary>Move a whole body (every bone, whatever it holds) to stand at <paramref name="at"/>, still.</summary>
        static void Put(GameObject body, Vector3 at, Vector3 facing)
        {
            var r = body.GetComponent<ActiveRagdoll>();
            if (r == null || r.Parts == null) return;
            var offset = at + Vector3.up * r.StandHeight - r.Pelvis.position;
            foreach (var rb in body.GetComponentsInChildren<Rigidbody>())
            {
                rb.position += offset;
                rb.transform.position += offset;
                if (!rb.isKinematic) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
            }
            r.FacingDirection = facing;
            Physics.SyncTransforms();
        }

        IEnumerator Shot(string name)
        {
            yield return new WaitForEndOfFrame();
            var path = System.IO.Path.Combine(Dir, name + ".png");
            ScreenCapture.CaptureScreenshot(path);
            Log("shot " + path);
            yield return null;
        }
    }
}
