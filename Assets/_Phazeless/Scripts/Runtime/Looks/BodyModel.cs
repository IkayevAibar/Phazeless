using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Looks
{
    /// <summary>
    /// A skinned model worn by a physics ragdoll and moved by it (a KayKit character, or the dark
    /// look's knight). Only looks: the ragdoll's colliders, bodies and joints are untouched, its
    /// primitives are no longer drawn. What the game puts on a body afterwards (armour, an elite's
    /// marks) asks the model how to show over it.
    /// </summary>
    public abstract class BodyModel : MonoBehaviour
    {
        /// <summary>The model (its holder, under the ragdoll's root).</summary>
        public GameObject Model { get; protected set; }

        /// <summary>The model's hip bone, which sits on the ragdoll's pelvis.</summary>
        public abstract Transform Hips { get; }

        /// <summary>The model draws hands of its own: the weapon's primitive hand is not drawn.</summary>
        public virtual bool HasHands => false;

        /// <summary>
        /// How much bigger than the ragdoll's primitive the model is around a bone: what is worn on
        /// that bone (armour, an elite's mark) is made this much bigger, so that it shows outside the model.
        /// </summary>
        public abstract Vector3 Bulk(BodyPartId part);

        /// <summary>Something put on a bone after the model: grown to show over it.</summary>
        public void Fit(Transform piece, BodyPartId on)
        {
            var k = Bulk(on);
            piece.localPosition = Vector3.Scale(piece.localPosition, k);
            piece.localScale = Vector3.Scale(piece.localScale, k);
        }

        /// <summary>The armour on a bone, after it was put on: shown as the model sees fit.</summary>
        public abstract void Wear(GameObject worn, BodyPartId on, bool isHelmet);

        /// <summary>The body wears a helmet now, or not.</summary>
        public virtual void ShowHelmet(bool on) { }

        /// <summary>What the body wears now (after every change): a model with armour of its own shows it as worn.</summary>
        public virtual void Dressed(Phazeless.Combat.Outfit outfit) { }

        /// <summary>Hides the primitive bones' renderers (their colliders stay); forceRenderingOff, so whatever turns renderers on and off still can.</summary>
        protected static void HidePrimitives(ActiveRagdoll ragdoll)
        {
            foreach (var part in ragdoll.Parts)
            {
                var visual = part.transform.Find("Visual");
                if (visual != null && visual.TryGetComponent<Renderer>(out var pr)) pr.forceRenderingOff = true;
            }
        }
    }
}
