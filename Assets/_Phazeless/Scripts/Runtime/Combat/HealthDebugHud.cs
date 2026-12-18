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
        }

        void OnDisable()
        {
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
            n.Text = damage.ToString("0.#") + WordFor(hit.Type);
        }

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

        /// <summary>The character this camera follows (the local player).</summary>
        static bool IsFollowed(Camera cam, Health h)
        {
            var follow = cam.GetComponent<Phazeless.CameraRig.FollowCamera>();
            return follow != null && follow.Target != null && follow.Target.GetComponentInParent<Health>() == h;
        }

        /// <summary>Small marks under the local player's bars: the dashes there are now, the next one filling up.</summary>
        static void DrawDashCharges(Health h, Rect bar, Texture2D tex)
        {
            int charges, max;
            float next;
            if (h.IsReplica) DashGauge.Local.Read(out charges, out max, out next); // a co-op client: its own count of its presses
            else PlayerMoves.ChargesOf(h, out charges, out max, out next);
            const float w = 9f, hgt = 4f, gap = 3f;
            float y = bar.yMax + (h.HasTwoPools ? bar.height * 0.5f + 4f : 3f);
            float x = bar.x;
            for (int i = 0; i < max; i++)
            {
                var r = new Rect(x + i * (w + gap), y, w, hgt);
                GUI.color = new Color(0f, 0f, 0f, 0.7f);
                GUI.DrawTexture(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), tex);
                GUI.color = new Color(1f, 0.85f, 0.35f);
                if (i < charges) GUI.DrawTexture(r, tex);
                else if (i == charges) GUI.DrawTexture(new Rect(r.x, r.y, r.width * Mathf.Clamp01(next), r.height), tex);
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
                if (!h.IsDead && h.Mode == CombatMode.Committed && IsFollowed(cam, h)) DrawDashCharges(h, bg, tex);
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
                _numberStyle.fontSize = _shadowStyle.fontSize = n.Type != DamageType.None && n.Damage >= 25f ? 19 : 14;
                GUI.color = new Color(1f, 1f, 1f, alpha);
                GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), n.Text, _shadowStyle);
                _numberStyle.normal.textColor = ColorFor(n.Type, n.Damage);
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
