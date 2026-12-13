using UnityEngine;

namespace Phazeless.Core
{
    /// <summary>
    /// Where every material the game builds from code comes from: a copy of one lit base material,
    /// tinted. The base is the asset Resources/Materials/PhazelessLit.mat (a copy of Unity's
    /// built-in Default-Material, made by Phazeless > Generate Lit Material).
    ///
    /// It has to be an asset: a player build only contains the shaders some asset in it uses, and
    /// nothing else in the project uses the Standard shader. Cloning a primitive's default material
    /// (what the builders did before) works in the editor, but in the player the shader is missing
    /// and everything renders magenta.
    /// </summary>
    public static class RuntimeMaterials
    {
        /// <summary>Resources path of the base material (Assets/_Phazeless/Resources/ + this + .mat).</summary>
        public const string BaseResourcePath = "Materials/PhazelessLit";

        // A loaded asset (or, without it, the built-in default material): never destroyed by us, and
        // Unity's null check notices if it was unloaded. Reset on entering Play mode, as domain reload
        // may be off.
        static Material _base;
        static bool _warned;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            _base = null;
            _warned = false;
        }

        /// <summary>The material every <see cref="Create"/> copies.</summary>
        public static Material Base
        {
            get
            {
                if (_base == null) _base = Resources.Load<Material>(BaseResourcePath);
                if (_base == null) _base = BorrowPrimitiveMaterial();
                return _base;
            }
        }

        /// <summary>A new material of this colour (lit, opaque). The caller owns it.</summary>
        public static Material Create(Color color)
        {
            var b = Base;
            // Named after its base, so it is plain which one a renderer's material was copied from.
            return new Material(b) { name = b.name, color = color };
        }

        /// <summary>
        /// The fallback when the asset is missing: the default material of a primitive, as before.
        /// It renders in the editor but not in a player build that has no Standard shader.
        /// </summary>
        static Material BorrowPrimitiveMaterial()
        {
            if (!_warned)
            {
                _warned = true;
                Debug.LogWarning($"[Phazeless] Resources/{BaseResourcePath}.mat is missing: using a primitive's default material, " +
                                 "which renders magenta in a player build. Run Phazeless > Generate Lit Material.");
            }
            var temp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            // Take the 1 m cube (and its collider, at the world origin where the player spawns) out
            // of the world at once: a live temporary cube there once launched the player.
            temp.SetActive(false);
            var shared = temp.GetComponent<Renderer>().sharedMaterial; // the built-in asset, outlives the cube
            Object.DestroyImmediate(temp);
            return shared;
        }
    }
}
