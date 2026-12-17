using Phazeless.Character;
using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// The local player's reach for what lies about: marks the item it would pick up, says so on
    /// the screen, and asks for it when G is pressed (X puts the shield down). It decides
    /// nothing: the request goes to the <see cref="ItemField"/>, or on a co-op client to the
    /// host (<see cref="Send"/>).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ItemHands : MonoBehaviour
    {
        public const string TakeKey = "G", PutDownKey = "X";

        /// <summary>The items around; asked every frame (a new floor has a new field).</summary>
        public System.Func<ItemField> Field;
        /// <summary>Client: takes the request to the host (put the shield down?, item id). Null: the field is asked directly.</summary>
        public System.Action<bool, ushort> Send;
        /// <summary>Off: no keys and nothing drawn (a player that plays by itself still uses <see cref="Take"/>).</summary>
        public bool ReadInput = true;

        /// <summary>What <see cref="Take"/> would ask for now; null if there is nothing in reach.</summary>
        public DroppedItem Focus { get; private set; }
        public string Prompt
        {
            get
            {
                if (Focus == null) return "";
                string prompt = $"[{TakeKey}] {Focus.Kind.Name()}";
                if (_arm == null) return prompt;
                if (Armours.Of(Focus.Kind) is ArmourSpec armour)
                {
                    var worn = Armour.WornBy(this).In(armour.Slot);
                    return prompt + (worn.HasValue ? $", instead of the {worn.Value.Name()}" : ", put it on");
                }
                // What else it costs, where that is not what one expects: with both hands full one thing is for the other.
                Loadouts.LeftOver(_arm.Loadout, _arm.Loadout.With(Focus.Kind), out bool weapon, out bool shield);
                if (Focus.Kind == ItemKind.Shield && weapon) return prompt + $", and drop the {_arm.Loadout.Weapon().Name()}";
                return shield ? prompt + ", and drop the shield" : prompt;
            }
        }

        ActiveRagdoll _ragdoll;
        Health _health;
        SwordArmController _arm;
        GUIStyle _style;

        /// <summary>It stands and has hands to pick something up with.</summary>
        public bool Able
        {
            get
            {
                if (_arm == null) _arm = GetComponent<SwordArmController>();
                if (_ragdoll == null) _ragdoll = GetComponent<ActiveRagdoll>();
                if (_health == null) _health = GetComponent<Health>();
                return _arm != null && _arm.Sword != null && !_arm.EmptyHanded && _ragdoll != null && !_ragdoll.IsLimp &&
                       _health != null && !_health.IsDead && _health.HasTwoPools; // two pools: the Committed mode, on a copy too
            }
        }

        void Update()
        {
            var field = Field?.Invoke();
            var focus = field != null && Able ? field.NearestFor(_ragdoll, _arm.Loadout) : null;
            if (focus != Focus)
            {
                if (Focus != null) Focus.Mark(false);
                Focus = focus;
                if (Focus != null) Focus.Mark(true);
            }
            if (!ReadInput) return;
            var input = PlayerInputReader.Read();
            if (input.TakePressed) Take();
            if (input.PutDownPressed) PutDownShield();
        }

        void OnDisable()
        {
            if (Focus != null) Focus.Mark(false);
            Focus = null;
        }

        /// <summary>Ask for the marked item. False if there is none.</summary>
        public bool Take()
        {
            if (Focus == null || !Able) return false;
            if (Send != null) Send(false, Focus.Id);
            else Field().AskToTake(_arm, Focus.Id);
            return true;
        }

        public bool PutDownShield()
        {
            if (!Able || _arm.Shield == null || Field?.Invoke() == null) return false;
            if (Send != null) Send(true, 0);
            else Field().AskToPutDown(_arm);
            return true;
        }

        void OnGUI()
        {
            if (Focus == null || Event.current.type != EventType.Repaint) return;
            if (ReadInput && PlayerInputReader.TakeKeyClaimed) return; // G is somebody else's now (a reward's altar): no prompt for it here
            var cam = Camera.main;
            if (cam == null) return;
            var at = cam.WorldToScreenPoint(Focus.Center);
            if (at.z <= 0f) return;
            if (_style == null)
                _style = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = false };
            _style.fontSize = Mathf.Max(15, Screen.height / 38);
            var content = new GUIContent(Prompt);
            var size = _style.CalcSize(content) + new Vector2(18f, 8f);
            // Below the item: above it stands whoever is about to pick it up.
            var rect = new Rect(at.x - size.x * 0.5f, Screen.height - at.y + Screen.height / 30f, size.x, size.y);
            var before = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.65f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = before;
            _style.normal.textColor = new Color(1f, 0.88f, 0.5f);
            GUI.Label(rect, content, _style);
        }
    }
}
