using System.Collections;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// -phazelessPathsTour dir: a built game photographs the paths by itself in the first room of its
    /// floor and quits: the path screen with a build of two paths, the storm stance's charges and its
    /// bolt on a skeleton that stands still, and a change to the heavy stance. The cards are laid as an
    /// altar would; the player is driven by the tour's own intents.
    /// </summary>
    public sealed class PathsTour : MonoBehaviour
    {
        public string Dir;
        public DungeonBootstrap Boot;
        CharacterIntent _intent;
        bool _tab;
        PerkCueKind _waitFor;
        bool _came;

        sealed class Feed : MonoBehaviour
        {
            public PathsTour Tour;
            CharacterIntentDriver _driver;
            void Update()
            {
                if (_driver == null) _driver = GetComponent<CharacterIntentDriver>();
                var i = Tour._intent;
                i.NextStance = Tour._tab;
                Tour._tab = false;
                _driver.Apply(in i, Time.deltaTime);
            }
        }

        static void Log(string m) => DungeonRun.Log("paths tour " + m);

        void OnEnable() => PerkCues.Happened += OnCue;
        void OnDisable() => PerkCues.Happened -= OnCue;
        void OnCue(PerkCue c) { if (c.Kind == _waitFor) _came = true; }

        IEnumerator Start()
        {
            System.IO.Directory.CreateDirectory(Dir);
            Application.runInBackground = true;
            while (Boot == null || Boot.Run == null || Boot.Run.Layout == null || Boot.Player == null || Boot.Rewards == null) yield return null;
            yield return new WaitForSeconds(1.5f);
            var player = Boot.Player;
            if (player.TryGetComponent<PlayerController>(out var pc)) pc.enabled = false;
            player.AddComponent<Feed>().Tour = this;
            var room = Boot.Run.Layout.FirstRoom.Interior;
            var mid = room.Center;

            // The build: the storm to its second step, the brute's stance (so a card of two paths opens), blood.
            var have = Boot.Rewards.Mine.Have;
            foreach (var id in new[] { UpgradeId.StanceStorm, UpgradeId.ChainLightning, UpgradeId.StanceHeavy, UpgradeId.Smite, UpgradeId.Bloodthirst })
                have.Add(id);
            have.Stance = Stance.Storm;
            Boot.Rewards.ApplyTo(player, Boot.Rewards.LocalSlot);
            yield return null;

            // 1. The path screen.
            Boot.PathScreen.Shown = true;
            yield return new WaitForSeconds(0.3f);
            yield return Shot("1-path-screen");
            Boot.PathScreen.Shown = false;

            // 2-3. The storm stance on a skeleton: a charge, then the bolt.
            var skeleton = Skeleton("Tour Skeleton");
            Put(skeleton, new Vector3(mid.x, 0f, mid.y + 1.2f), Vector3.back);
            Put(player, new Vector3(mid.x, 0f, mid.y), Vector3.forward);
            Face(player, new Vector3(mid.x, 0f, mid.y + 5f));
            yield return new WaitForSeconds(0.8f);
            yield return Shot("2-storm-stance");
            _intent.Attack = true;
            yield return Until(PerkCueKind.Charge, 10f);
            yield return Shot("3-storm-charge");
            yield return Until(PerkCueKind.Lightning, 15f);
            yield return Shot("4-storm-bolt");
            _intent.Attack = false;
            yield return new WaitForSeconds(1.5f);

            // 5. Tab round to the heavy stance (storm, normal, heavy): the word under the bar, the blade's light.
            var arm = player.GetComponent<SwordArmController>();
            for (int press = 0; press < 3 && arm.Stance != Stance.Heavy; press++)
            {
                _waitFor = PerkCueKind.StanceChanged;
                _came = false;
                _tab = true;
                float until = Time.time + 2f;
                while (!_came && Time.time < until) yield return null;
                if (arm.Stance != Stance.Heavy) yield return new WaitForSeconds(0.6f); // the change holds blows (and the next change) back
            }
            yield return new WaitForSeconds(0.08f);
            yield return Shot("5-stance-heavy");
            _intent.Attack = true;
            yield return new WaitForSeconds(2.5f);
            yield return Shot("6-heavy-blow");
            _intent.Attack = false;

            var moves = player.GetComponent<PlayerMoves>();
            Log($"done: stance {player.GetComponent<SwordArmController>().Stance}, storm bolts {(moves != null ? moves.StormBolts : 0)}, charges {(moves != null ? moves.Charges : 0)}");
            yield return new WaitForSeconds(0.5f);
            Application.Quit();
        }

        IEnumerator Until(PerkCueKind kind, float seconds)
        {
            _waitFor = kind;
            _came = false;
            float until = Time.time + seconds;
            while (!_came && Time.time < until) yield return null;
            if (!_came) Log("no " + kind + " in " + seconds + " s");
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
            go.GetComponent<Health>().MaxHealth = 1000f;
            if (go.TryGetComponent<SwordArmController>(out var arm)) arm.AutoParry = false;
            return go;
        }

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
