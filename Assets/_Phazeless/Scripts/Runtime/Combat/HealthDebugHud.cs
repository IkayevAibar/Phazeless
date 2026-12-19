using System.Collections.Generic;
using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// DEBUG overlay (IMGUI). Drop one anywhere: it finds every <see cref="Health"/> in the
    /// scene, draws a small bar above each head and short-lived floating damage numbers
    /// where hits landed. Not meant for the shipped game UI.
    /// </summary>
    public class HealthDebugHud : MonoBehaviour
    {
        [Tooltip("Seconds between scans for new or destroyed Health components.")]
        public float RefreshInterval = 1f;
        public Vector2 BarSize = new Vector2(60f, 7f);
        [Tooltip("World offset above the head bone's pivot.")]
        public float BarHeightAboveHead = 0.45f;
        public float NumberLifetime = 1.0f;
        public float NumberRise = 0.5f;

        struct Entry
        {
            public Health Health;
            public ActiveRagdoll Ragdoll;
        }

        struct FloatingNumber
        {
            public Vector3 Point;
            public float StartTime;
            public float Damage;
            public string Text;
            public DamageType Type;
            /// <summary>What a card made of it (a critical blow...); a heal is shown green, as <see cref="Healed"/>.</summary>
            public HitMark Mark;
            public bool Healed;
        }

        const int MaxNumbers = 32;

        readonly List<Entry> _entries = new List<Entry>();
        readonly FloatingNumber[] _numbers = new FloatingNumber[MaxNumbers];
        int _nextNumber;
        float _nextRefresh;
        System.Action<HitInfo, float> _onDamaged;
        GUIStyle _numberStyle;
        GUIStyle _shadowStyle;

        void Awake()
        {
            _onDamaged = OnDamaged;
            for (int i = 0; i < MaxNumbers; i++) _numbers[i].StartTime = float.NegativeInfinity;
        }

        void OnEnable()
        {
            Refresh();
            PerkCues.Happened += OnPerkCue;
        }

        void OnDisable()
        {
            PerkCues.Happened -= OnPerkCue;
            for (int i = 0; i < _entries.Count; i++)
            {
                var h = _entries[i].Health;
                if (!ReferenceEquals(h, null)) h.Damaged -= _onDamaged;
            }
            _entries.Clear();
        }

        void Update()
        {
            if (Time.unscaledTime >= _nextRefresh) Refresh();
        }

        void Refresh()
        {
            _nextRefresh = Time.unscaledTime + Mathf.Max(0.1f, RefreshInterval);

            // Drop destroyed ones (Unity null) — the C# object still exists, so unsubscribing is safe.
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                var h = _entries[i].Health;
                if (h == null)
                {
                    if (!ReferenceEquals(h, null)) h.Damaged -= _onDamaged;
                    _entries.RemoveAt(i);
                }
            }

            var found = FindObjectsByType<Health>();
            for (int i = 0; i < found.Length; i++)
            {
                var h = found[i];
                if (Contains(h)) continue;
                h.Damaged += _onDamaged;
                _entries.Add(new Entry { Health = h, Ragdoll = h.GetComponent<ActiveRagdoll>() });
            }
        }

        bool Contains(Health h)
        {
            for (int i = 0; i < _entries.Count; i++)
                if (ReferenceEquals(_entries[i].Health, h)) return true;
            return false;
        }

        void OnDamaged(HitInfo hit, float damage)
        {
            ref var n = ref _numbers[_nextNumber];
            _nextNumber = (_nextNumber + 1) % MaxNumbers;
            n.Point = hit.Point;
            n.StartTime = Time.time;
            n.Damage = damage;
            n.Type = hit.Type;
            n.Mark = hit.Mark;
            n.Healed = false;
            n.Text = MarkWord(hit.Mark) + damage.ToString("0.#") + WordFor(hit.Type);
        }

        /// <summary>Health given back by a card (for a kill, second wind): a green number over the one healed.</summary>
        void OnPerkCue(PerkCue cue)
        {
            // The storm's charges, as every peer is told them (a client has no PlayerMoves of its own to ask).
            if (cue.By != null)
            {
                if (cue.Kind == PerkCueKind.Charge) _charges[cue.By] = Mathf.RoundToInt(cue.Value);
                else if (cue.Kind == PerkCueKind.Lightning || cue.Kind == PerkCueKind.StanceChanged) _charges.Remove(cue.By);
            }
            if ((cue.Kind != PerkCueKind.Heal && cue.Kind != PerkCueKind.SecondWind) || !(cue.Value > 0f)) return;
            ref var n = ref _numbers[_nextNumber];
            _nextNumber = (_nextNumber + 1) % MaxNumbers;
            n.Point = cue.Point + Vector3.up * 0.3f;
            n.StartTime = Time.time;
            n.Damage = cue.Value;
            n.Type = DamageType.None;
            n.Mark = HitMark.None;
            n.Healed = true;
            n.Text = (cue.Kind == PerkCueKind.SecondWind ? "второе дыхание +" : "+") + cue.Value.ToString("0");
        }

        readonly System.Collections.Generic.Dictionary<Health, int> _charges = new System.Collections.Generic.Dictionary<Health, int>();
        GUIStyle _stanceStyle;

        /// <summary>Charges of the storm stance shown under this one's bar (tests).</summary>
        public int ChargesShown(Health h) => h != null && _charges.TryGetValue(h, out var n) ? n : 0;

        /// <summary>A player's stance under its bar, and the storm's charges as pips (not Normal: nothing).</summary>
        void DrawStance(Health h, Rect bg, Texture2D tex)
        {
            if (h.IsDead || !h.TryGetComponent<SwordArmController>(out var arm) || arm.Stance == Stance.Normal) return;
            if (_stanceStyle == null)
            {
                _stanceStyle = new GUIStyle(_numberStyle) { fontSize = 11, fontStyle = FontStyle.Bold };
            }
            var colour = StanceTuning.Colour(arm.Stance);
            float y = bg.yMax + (h.HasTwoPools ? BarSize.y * 0.5f + 3f : 2f);
            var r = new Rect(bg.center.x - 80f, y, 160f, 14f);
            GUI.color = Color.white;
            var old = _stanceStyle.normal.textColor;
            _stanceStyle.normal.textColor = Color.black;
            GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), StanceTuning.Name(arm.Stance), _stanceStyle);
            _stanceStyle.normal.textColor = colour;
            GUI.Label(r, StanceTuning.Name(arm.Stance), _stanceStyle);
            _stanceStyle.normal.textColor = old;
            int charges = ChargesShown(h);
            if (arm.Stance != Stance.Storm && charges == 0) return;
            const float pip = 6f, gap = 3f;
            int n = StanceTuning.StormCharges;
            float x = bg.center.x - (n * pip + (n - 1) * gap) * 0.5f;
            for (int i = 0; i < n; i++)
            {
                var pr = new Rect(x + i * (pip + gap), r.yMax + 1f, pip, pip);
                GUI.color = new Color(0f, 0f, 0f, 0.7f);
                GUI.DrawTexture(new Rect(pr.x - 1f, pr.y - 1f, pr.width + 2f, pr.height + 2f), tex);
                GUI.color = i < charges ? StanceTuning.Colour(Stance.Storm) : new Color(0.25f, 0.3f, 0.4f, 0.9f);
                GUI.DrawTexture(pr, tex);
            }
        }

        /// <summary>The word in front of a number that a card changed (the colour says it too, but nobody has to tell colours apart).</summary>
        static string MarkWord(HitMark mark) =>
            (mark & HitMark.Lightning) != 0 ? "МОЛНИЯ " : (mark & HitMark.Crit) != 0 ? ((mark & HitMark.Smite) != 0 ? "КАРА КРИТ " : "КРИТ ")
            : (mark & HitMark.Smite) != 0 ? "КАРА " : (mark & HitMark.Cleave) != 0 ? "РАССЕЧЕНИЕ " : "";

        static Color MarkColor(HitMark mark) =>
            (mark & HitMark.Lightning) != 0 ? new Color(0.55f, 0.85f, 1f) : (mark & HitMark.Crit) != 0 ? new Color(1f, 0.82f, 0.15f)
            : (mark & HitMark.Smite) != 0 ? new Color(1f, 0.95f, 0.6f) : new Color(1f, 0.55f, 0.85f);

        /// <summary>The word as well as the colour: nobody has to tell colours apart.</summary>
        static string WordFor(DamageType type)
        {
            switch (type)
            {
                case DamageType.Blunt: return " crush";
                case DamageType.Cutting: return " cut";
                case DamageType.Piercing: return " stab";
                default: return "";
            }
        }

        static Color ColorFor(DamageType type, float damage)
        {
            switch (type)
            {
                case DamageType.Blunt: return new Color(0.55f, 0.7f, 1f); // as the bar it empties
                case DamageType.Cutting: return new Color(1f, 0.35f, 0.25f);
                case DamageType.Piercing: return new Color(1f, 0.9f, 0.3f);
                default: return damage >= 25f ? new Color(1f, 0.25f, 0.2f) : new Color(1f, 0.9f, 0.3f);
            }
        }

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            var cam = Camera.main;
            if (cam == null) return;

            if (_numberStyle == null)
            {
                _numberStyle = new GUIStyle(GUI.skin.label)
                {
                    fontStyle = FontStyle.Bold,
                    fontSize = 14,
                    alignment = TextAnchor.MiddleCenter,
                    // One line, however long: "52,0 crush" in the big letters is wider than its
                    // box, was broken in two, and the box cut both lines in half.
                    wordWrap = false,
                    clipping = TextClipping.Overflow,
                };
                _shadowStyle = new GUIStyle(_numberStyle);
                _shadowStyle.normal.textColor = Color.black;
            }

            var oldColor = GUI.color;
            var tex = Texture2D.whiteTexture;

            // Health bars.
            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                var h = e.Health;
                if (h == null || !h.isActiveAndEnabled) continue;

                Vector3 world = HeadPosition(e) + Vector3.up * BarHeightAboveHead;
                if (!ToGui(cam, world, out Vector2 p)) continue;

                var bg = new Rect(p.x - BarSize.x * 0.5f, p.y - BarSize.y * 0.5f, BarSize.x, BarSize.y);
                GUI.color = new Color(0f, 0f, 0f, 0.7f);
                GUI.DrawTexture(new Rect(bg.x - 1f, bg.y - 1f, bg.width + 2f, bg.height + 2f), tex);

                float frac = h.MaxHealth > 0f ? Mathf.Clamp01(h.Wounds / h.MaxHealth) : 0f;
                if (h.IsDead)
                {
                    GUI.color = new Color(0.35f, 0.35f, 0.35f, 0.9f);
                    GUI.DrawTexture(bg, tex);
                }
                else
                {
                    GUI.color = Color.Lerp(Color.red, Color.green, frac);
                    GUI.DrawTexture(new Rect(bg.x, bg.y, bg.width * frac, bg.height), tex);
                }
                // An elite's name (or the brute's), over its bar.
                if (!h.IsDead && h.TryGetComponent<Phazeless.AI.EnemyNameplate>(out var plate) && !string.IsNullOrEmpty(plate.Text))
                {
                    var label = new Rect(bg.center.x - 120f, bg.y - 22f, 240f, 20f);
                    GUI.color = Color.white;
                    GUI.Label(new Rect(label.x + 1f, label.y + 1f, label.width, label.height), plate.Text, _shadowStyle);
                    var old = _numberStyle.normal.textColor;
                    _numberStyle.normal.textColor = plate.Color;
                    GUI.Label(label, plate.Text, _numberStyle);
                    _numberStyle.normal.textColor = old;
                }
                if (h.HasTwoPools && !h.IsDead)
                {
                    // Under the health bar, thinner: what blunt blows have left of it.
                    var under = new Rect(bg.x, bg.yMax + 1f, bg.width, Mathf.Max(2f, BarSize.y * 0.5f));
                    GUI.color = new Color(0f, 0f, 0f, 0.7f);
                    GUI.DrawTexture(new Rect(under.x - 1f, under.y, under.width + 2f, under.height + 1f), tex);
                    GUI.color = new Color(0.55f, 0.7f, 1f);
                    GUI.DrawTexture(new Rect(under.x, under.y, under.width * (h.MaxHealth > 0f ? Mathf.Clamp01(h.Daze / h.MaxHealth) : 0f), under.height), tex);
                }
                DrawStance(h, bg, tex);
            }

            // Floating damage numbers.
            float now = Time.time;
            float life = Mathf.Max(0.05f, NumberLifetime);
            for (int i = 0; i < MaxNumbers; i++)
            {
                ref var n = ref _numbers[i];
                float age = now - n.StartTime;
                if (age < 0f || age > life || n.Text == null) continue;

                float t = age / life;
                if (!ToGui(cam, n.Point + Vector3.up * (NumberRise * t), out Vector2 p)) continue;

                float alpha = 1f - t * t;
                var r = new Rect(p.x - 50f, p.y - 14f, 100f, 28f);
                // With a type the colour is taken, so a big blow is written bigger.
                // A card's blow (a critical one, lightning...) is written biggest, in its own colour; a heal is green.
                _numberStyle.fontSize = _shadowStyle.fontSize = n.Mark != HitMark.None ? 22 : n.Type != DamageType.None && n.Damage >= 25f ? 19 : 14;
                if (n.Mark != HitMark.None) r = new Rect(p.x - 110f, p.y - 16f, 220f, 32f);
                GUI.color = new Color(1f, 1f, 1f, alpha);
                GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), n.Text, _shadowStyle);
                _numberStyle.normal.textColor = n.Healed ? new Color(0.35f, 1f, 0.45f) : n.Mark != HitMark.None ? MarkColor(n.Mark) : ColorFor(n.Type, n.Damage);
                GUI.Label(r, n.Text, _numberStyle);
            }

            GUI.color = oldColor;
        }

        static Vector3 HeadPosition(in Entry e)
        {
            var rd = e.Ragdoll;
            if (rd != null && rd.Parts != null)
            {
                int i = (int)BodyPartId.Head;
                if (i < rd.Parts.Length && rd.Parts[i] != null && rd.Parts[i].Body != null)
                    return rd.Parts[i].Body.position;
            }
            return e.Health.transform.position + Vector3.up * 1.6f;
        }

        /// <summary>World point to IMGUI coordinates (y flipped). False if behind the camera.</summary>
        static bool ToGui(Camera cam, Vector3 world, out Vector2 gui)
        {
            Vector3 sp = cam.WorldToScreenPoint(world);
            if (sp.z <= 0f)
            {
                gui = default;
                return false;
            }
            gui = new Vector2(sp.x, Screen.height - sp.y);
            return true;
        }
    }
}
