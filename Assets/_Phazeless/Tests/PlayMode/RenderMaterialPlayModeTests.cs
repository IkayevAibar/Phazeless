using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Core;
using Phazeless.Sandbox;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// Guards against the magenta player build. Every material is made at runtime; a player only
    /// contains the shaders that assets in it use, so they must all be copies of the
    /// Resources material (which pulls the Standard shader into the build), not of a primitive's
    /// default material (which renders in the editor but not in a build).
    /// </summary>
    public class RenderMaterialPlayModeTests
    {
        const string ShaderName = "Standard";

        float _savedFixedDt;
        int _savedSolverIterations, _savedVelocityIterations;
        Scene _scene;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _savedFixedDt = Time.fixedDeltaTime;
            _savedSolverIterations = Physics.defaultSolverIterations;
            _savedVelocityIterations = Physics.defaultSolverVelocityIterations;
            // An empty scene of our own: everything the bootstrap creates lands in it and goes with it.
            _scene = SceneManager.CreateScene("Render Material Test");
            SceneManager.SetActiveScene(_scene);
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_scene.IsValid() && _scene.isLoaded) yield return SceneManager.UnloadSceneAsync(_scene);
            yield return null;
            Time.fixedDeltaTime = _savedFixedDt;
            Physics.defaultSolverIterations = _savedSolverIterations;
            Physics.defaultSolverVelocityIterations = _savedVelocityIterations;
        }

        static Material LoadBase()
        {
            var mat = Resources.Load<Material>(RuntimeMaterials.BaseResourcePath);
            Assert.IsNotNull(mat, $"Resources/{RuntimeMaterials.BaseResourcePath}.mat is missing (Phazeless > Generate Lit Material)");
            Assert.IsNotNull(mat.shader, "The lit material has no shader");
            Assert.AreEqual(ShaderName, mat.shader.name, "The lit material does not use the Standard shader");
            return mat;
        }

        [Test]
        public void LitMaterial_InResources_UsesStandardShader()
        {
            var mat = LoadBase();
            Assert.IsTrue(mat.shader.isSupported, "The Standard shader is not supported here");
            Assert.AreEqual(mat.shader, RuntimeMaterials.Create(Color.red).shader, "RuntimeMaterials.Create does not copy the lit material");
        }

        [UnityTest]
        public IEnumerator Sandbox_EveryBuiltRenderer_UsesTheLitMaterialsShader()
        {
            var baseMat = LoadBase();
            var shader = baseMat.shader;

            var bootstrapGo = new GameObject("Sandbox");
            var bootstrap = bootstrapGo.AddComponent<SandboxBootstrap>(); // Awake builds the arena, player and dummy
            yield return null; // Start: the player's sword is built
            yield return null;

            var groups = new List<(string label, GameObject root)>();
            var env = GameObject.Find("Environment");
            Assert.IsNotNull(env, "No Environment");
            var floor = env.transform.Find("Floor");
            Assert.IsNotNull(floor, "No Floor");
            groups.Add(("floor", floor.gameObject));
            Assert.IsNotEmpty(bootstrap.Crates, "No crates");
            foreach (var crate in bootstrap.Crates) groups.Add(("crate", crate.gameObject));

            Assert.IsNotNull(bootstrap.Player, "No Player");
            var arm = bootstrap.Player.GetComponent<SwordArmController>();
            Assert.IsNotNull(arm, "Player has no SwordArmController");
            Assert.IsNotNull(arm.Sword, "Player has no sword");
            groups.Add(("sword", arm.Sword.gameObject));
            foreach (var part in bootstrap.Player.GetComponent<ActiveRagdoll>().Parts) groups.Add(("player ragdoll", part.gameObject));
            Assert.IsNotNull(bootstrap.Dummy, "No Training Dummy");
            foreach (var part in bootstrap.Dummy.GetComponent<ActiveRagdoll>().Parts) groups.Add(("dummy ragdoll", part.gameObject));

            var wrong = new List<string>();
            var counts = new Dictionary<string, int>();
            foreach (var (label, root) in groups)
            {
                var renderers = root.GetComponentsInChildren<Renderer>();
                counts[label] = (counts.TryGetValue(label, out int n) ? n : 0) + renderers.Length;
                foreach (var r in renderers)
                {
                    var m = r.sharedMaterial;
                    // The shader alone does not tell: in the editor a primitive's default material uses
                    // the same Standard shader, but in a player build it has none. The name says
                    // which material it was copied from (RuntimeMaterials names copies after the base).
                    if (m == null || m.shader != shader || m.name != baseMat.name)
                        wrong.Add($"{label} {r.name}: {(m == null ? "no material" : $"material '{m.name}', shader '{m.shader.name}'")}");
                }
            }
            foreach (var kv in counts)
                Assert.That(kv.Value, Is.GreaterThan(0), $"No renderers found on the {kv.Key}");
            Assert.IsEmpty(wrong, "Renderers not using the lit material's shader:\n" + string.Join("\n", wrong));
        }
    }
}
