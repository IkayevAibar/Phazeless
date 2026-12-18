using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Combat;
using Phazeless.Dungeon;
using Phazeless.Looks;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The KayKit look is only a look: the same floor, the same enemy with the same weapon,
    /// shield and armour, built in either look, have the same colliders, bodies and joints;
    /// in the KayKit look's dark version (torches, the grim materials, human proportions, the
    /// knight on people, the brute and the warden) and its bright one alike.
    /// </summary>
    public class KayKitLookPlayModeTests
    {
        readonly List<GameObject> _made = new List<GameObject>();

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            foreach (var g in _made) if (g != null) Object.Destroy(g);
            _made.Clear();
            Look.KayKitOn = false;
            Look.DarkOn = true;
            yield return null;
        }

        [Test]
        public void Look_Switches_PickTheLook()
        {
            Assume.That(KayKit.Present, "the KayKit packs are not in the project");
            // The built game: dark KayKit unless told otherwise.
            Assert.IsTrue(Look.Decide(new string[0], false));
            Assert.IsTrue(Look.DecideDark(new string[0]));
            Assert.IsFalse(Look.Decide(new[] { Look.PrimitiveOption }, false));
            Assert.IsTrue(Look.Decide(new[] { Look.BrightOption }, false));
            Assert.IsFalse(Look.DecideDark(new[] { Look.BrightOption }));
            // The editor: primitives unless told otherwise; either KayKit switch turns KayKit on.
            Assert.IsFalse(Look.Decide(new string[0], true));
            Assert.IsTrue(Look.Decide(new[] { Look.KayKitOption }, true));
            Assert.IsTrue(Look.DecideDark(new[] { Look.KayKitOption }));
            Assert.IsTrue(Look.Decide(new[] { Look.BrightOption }, true));
            // Dark is only ever a KayKit look's.
            Look.KayKitOn = false;
            Look.DarkOn = true;
            Assert.IsFalse(Look.DarkOn);
        }

        static string F(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "({0:F4},{1:F4},{2:F4})", v.x, v.y, v.z);

        /// <summary>Every collider, body and joint under a root, in a form that two builds can be compared by.</summary>
        static List<string> Physics(GameObject root)
        {
            var lines = new List<string>();
            foreach (var c in root.GetComponentsInChildren<Collider>(true))
            {
                string shape = c is BoxCollider b ? "box " + F(b.center) + F(b.size)
                    : c is CapsuleCollider k ? $"capsule {F(k.center)} r{k.radius:F4} h{k.height:F4} d{k.direction}"
                    : c is SphereCollider s ? $"sphere {F(s.center)} r{s.radius:F4}" : c.GetType().Name;
                // Where a body is is the simulation's business (a frame of it has run): only where a collider sits on its body.
                bool onABody = c.GetComponent<Rigidbody>() != null;
                lines.Add($"collider {c.name} {shape} trigger={c.isTrigger} enabled={c.enabled} layer={c.gameObject.layer} " +
                          $"at {(onABody ? "its body" : F(c.transform.localPosition))} scale {F(c.transform.localScale)} material={(c.sharedMaterial != null ? c.sharedMaterial.name : "-")}");
            }
            foreach (var r in root.GetComponentsInChildren<Rigidbody>(true))
                lines.Add($"body {r.name} mass {r.mass:F4} com {F(r.centerOfMass)} inertia {F(r.inertiaTensor)} kinematic={r.isKinematic}");
            foreach (var j in root.GetComponentsInChildren<Joint>(true))
                lines.Add($"joint {j.name} to {(j.connectedBody != null ? j.connectedBody.name : "-")} anchor {F(j.anchor)}");
            return lines;
        }

        static void AssertSame(List<string> primitive, List<string> kaykit, string what)
        {
            var missing = primitive.Except(kaykit).ToList();
            var extra = kaykit.Except(primitive).ToList();
            Assert.IsEmpty(missing.Concat(extra.Select(e => "+ " + e)), $"{what}: the KayKit look changed the physics:\n" + string.Join("\n", missing.Concat(extra.Select(e => "+ " + e)).Take(20)));
            Assert.AreEqual(primitive.Count, kaykit.Count, what);
        }

        [UnityTest]
        public IEnumerator KayKit_Floor_HasTheSamePhysics_AndLooksDoNotCollide([Values] bool dark)
        {
            Assume.That(KayKit.Present, "the KayKit packs are not in the project");
            Look.DarkOn = dark;
            var layout = DungeonGenerator.Generate(12, DungeonParameters.Default);
            var lists = new List<string>[2];
            for (int i = 0; i < 2; i++)
            {
                Look.KayKitOn = i == 1;
                var world = DungeonBuilder.Build(layout, i == 1 ? new KayKitDungeonModules() : (IDungeonModules)new PrimitiveDungeonModules(), null);
                _made.Add(world.gameObject);
                yield return null;
                lists[i] = Physics(world.gameObject);
                if (i == 1)
                {
                    foreach (var col in world.GetComponentsInChildren<Collider>(true))
                        Assert.IsTrue(col.GetComponent<Renderer>() == null, $"{col.name}: a look with a collider");
                    Assert.That(world.GetComponentsInChildren<Renderer>().Count(r => r.sharedMaterial != null && r.sharedMaterial.mainTexture != null), Is.GreaterThan(100), "hardly any KayKit model on the floor");
                }
                Object.Destroy(world.gameObject);
                yield return null;
            }
            AssertSame(lists[0], lists[1], "floor of seed 12");
        }

        [UnityTest]
        public IEnumerator KayKit_Bodies_HaveTheSamePhysics_AndShowTheModel([Values(EnemyKind.Skeleton, EnemyKind.Ghoul, EnemyKind.Brute, EnemyKind.Warden)] EnemyKind kind, [Values] bool dark)
        {
            Assume.That(KayKit.Present, "the KayKit packs are not in the project");
            Look.DarkOn = dark;
            var lists = new List<string>[2];
            for (int i = 0; i < 2; i++)
            {
                Look.KayKitOn = i == 1;
                var go = new GameObject("Enemy " + kind);
                _made.Add(go);
                var brain = SkeletonBuilder.Build(go, seed: 5, loadout: kind == EnemyKind.Brute ? Loadout.Mace : Loadout.SwordShield, kind: kind,
                    wears: Outfit.Of(ItemKind.Mail, ItemKind.Helmet));
                brain.enabled = false;
                yield return null;
                lists[i] = Physics(go);
                var model = go.GetComponent<BodyModel>();
                if (i == 1)
                {
                    Assert.IsNotNull(model, "no KayKit model on the body");
                    // In the dark look the brute and the warden are knights, the skeleton and the ghoul skeletons (realistic models: a renderer for the body, one for each part); KayKit characters in the bright look.
                    var expected = kind == EnemyKind.Brute || kind == EnemyKind.Warden ? Rig.Knight : Rig.Skeleton;
                    bool real = dark && RigBody.Present(expected);
                    Assert.AreEqual(real, model is RigBody, "which model");
                    if (real) Assert.AreSame(expected, ((RigBody)model).Rig, "which realistic model");
                    Assert.That(go.GetComponentsInChildren<SkinnedMeshRenderer>().Length, Is.GreaterThan(real ? 0 : 3));
                    if (real && expected == Rig.Knight)
                        // Worn armour is not drawn over the knight's plate.
                    {
                        var worn = go.GetComponentsInChildren<Transform>().Where(t => t.name == Armours.Of(ItemKind.Mail).Name || t.name == Armours.Of(ItemKind.Helmet).Name).ToList();

                        Assert.IsTrue(worn.SelectMany(t => t.GetComponentsInChildren<Renderer>()).All(r => r.forceRenderingOff), "armour drawn over the knight");
                    }
                    foreach (var part in go.GetComponent<Phazeless.Character.ActiveRagdoll>().Parts)
                        Assert.IsTrue(part.transform.Find("Visual").GetComponent<Renderer>().forceRenderingOff, part.name + "'s primitive is still drawn");
                    // A held weapon and the shield show a model.
                    var arm = go.GetComponent<SwordArmController>();
                    // (A mace has no model in the packs: its primitives, in a matte material. In the dark
                    // look every weapon is its own pieces, in dull steel, rusty iron and old wood.)
                    Assert.IsTrue(arm.Sword.GetComponentsInChildren<Renderer>().Any(r => r.enabled && !r.forceRenderingOff && r.name != "Hand" && (kind == EnemyKind.Brute || dark || r.sharedMaterial.mainTexture != null)), "the weapon shows no model");
                    if (arm.Shield != null)
                        Assert.IsTrue(arm.Shield.GetComponentsInChildren<Renderer>().Any(r => r.enabled && !r.forceRenderingOff && r.sharedMaterial.mainTexture != null), "the shield shows no model");
                    // Its pelvis is where the ragdoll's is. The model follows in LateUpdate, and physics has
                    // stepped since the last one (how many times depends on the frame's length): follow now.
                    model.SendMessage("LateUpdate");
                    var hips = model.Hips;
                    Assert.That(Vector3.Distance(hips.position, go.GetComponent<Phazeless.Character.ActiveRagdoll>().Pelvis.transform.position), Is.LessThan(0.01f));
                }
                else Assert.IsNull(model, "a KayKit model in the primitive look");
                Object.Destroy(go);
                yield return null;
            }
            AssertSame(lists[0], lists[1], kind.ToString());
        }

        /// <summary>
        /// A player: the same physics in the primitive look and the dark look, where he is the
        /// knight, whose right fist is round the weapon's grip and whose soles are on the ragdoll's.
        /// </summary>
        [UnityTest]
        public IEnumerator Knight_Player_HasTheSamePhysics_HoldsTheGrip_StandsOnItsSoles()
        {
            Assume.That(KayKit.Present, "the KayKit packs are not in the project");
            Look.DarkOn = true;
            var lists = new List<string>[2];
            for (int i = 0; i < 2; i++)
            {
                Look.KayKitOn = i == 1;
                if (i == 1) Assume.That(RigBody.Present(Rig.Knight), "the knight is not in the project");
                var go = new GameObject("Player");
                _made.Add(go);
                go.SetActive(false);
                var body = go.AddComponent<Phazeless.Character.ActiveRagdoll>();
                go.SetActive(true);
                go.AddComponent<Health>();
                var arm = go.AddComponent<SwordArmController>();
                arm.Equip(Loadout.SwordShield);
                arm.EnsureInitialized();
                yield return null;
                lists[i] = Physics(go);
                var model = go.GetComponent<BodyModel>();
                if (i == 1)
                {
                    Assert.IsInstanceOf<RigBody>(model);
                    Assert.AreSame(Rig.Knight, ((RigBody)model).Rig);
                    foreach (var part in body.Parts)
                        Assert.IsTrue(part.transform.Find("Visual").GetComponent<Renderer>().forceRenderingOff, part.name + "'s primitive is still drawn");
                    Assert.IsTrue(arm.Sword.GetComponentsInChildren<Renderer>().Where(r => r.name == "Hand").All(r => r.forceRenderingOff), "the primitive hand is drawn in the knight's");
                    model.SendMessage("LateUpdate");
                    var bones = model.Model.GetComponentsInChildren<Transform>().ToDictionary(t => t.name);
                    Assert.That(Vector3.Distance(model.Hips.position, body.Pelvis.transform.position), Is.LessThan(0.01f));
                    // The fist (the middle finger's joints) round the grip, the weapon's origin.
                    var fist = (bones["RightHandMiddle1"].position + bones["RightHandMiddle2"].position + bones["RightHandMiddle3"].position) / 3f;
                    Assert.That(Vector3.Distance(fist, arm.Sword.transform.position), Is.LessThan(0.03f), "the fist is off the grip");
                    // Each sole as high as the ragdoll's foot's bottom, within 3 cm.
                    foreach (var (s, id) in new[] { ("Left", Phazeless.Character.BodyPartId.FootL), ("Right", Phazeless.Character.BodyPartId.FootR) })
                    {
                        var visual = body.Part(id).transform.Find("Visual");
                        float bottom = visual.TransformPoint(new Vector3(0f, -0.5f, 0f)).y;
                        Assert.That(Mathf.Abs(bones[s + "Toe_End"].position.y - bottom), Is.LessThan(0.03f), s + " sole off the ragdoll's");
                    }
                }
                else Assert.IsNull(model);
                Object.Destroy(go);
                yield return null;
            }
            AssertSame(lists[0], lists[1], "player");
        }

        [UnityTest]
        public IEnumerator KayKit_EveryWeapon_HasTheSameColliders([Values] bool shield, [Values] bool dark)
        {
            Assume.That(KayKit.Present, "the KayKit packs are not in the project");
            Look.DarkOn = dark;
            foreach (var spec in Weapons.All)
            {
                if (spec.Nothing) continue;
                var lists = new List<string>[2];
                for (int i = 0; i < 2; i++)
                {
                    Look.KayKitOn = i == 1;
                    var item = DroppedItem.Build(null, 1, shield ? ItemKind.Shield : spec.Kind, new ItemPose { Position = new Vector3(0f, 1f, 0f), Rotation = Quaternion.identity });
                    _made.Add(item.gameObject);
                    lists[i] = Physics(item.gameObject);
                    Object.DestroyImmediate(item.gameObject);
                }
                AssertSame(lists[0], lists[1], shield ? "shield" : spec.Name);
                if (shield) break;
            }
            yield return null;
        }
    }
}
