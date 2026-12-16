using UnityEngine;

namespace Phazeless.Character
{
    /// <summary>
    /// How thick the parts of a body are compared with a player's: what is seen and what is hit.
    /// The bones, their lengths and their weights stay, so everything that moves a body works
    /// for any shape.
    /// </summary>
    public sealed class BodyShape
    {
        readonly Vector3[] _scale = new Vector3[System.Enum.GetValues(typeof(BodyPartId)).Length];

        public BodyShape()
        {
            for (int i = 0; i < _scale.Length; i++) _scale[i] = Vector3.one;
        }

        public BodyShape Scale(BodyPartId part, float x, float y, float z)
        {
            _scale[(int)part] = new Vector3(x, y, z);
            return this;
        }

        public Vector3 this[BodyPartId part] => _scale[(int)part];
    }
}
