using System.Collections.Generic;
using Phazeless.Combat;
using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// The path screen (P; Russian, IMGUI on the 720 pixel canvas like the reward cards): the run's
    /// build so far. A column for each path (the duelist, the brute, the storm, blood), its steps
    /// from the stance at the top to the summit at the bottom, and under them the cards of two paths.
    /// What is taken is lit in the path's colour, what could be offered now is plain, what is still
    /// shut is grey and says what opens it. And the stance the player is in now (Tab changes it).
    /// It stops nothing and takes no input but its own key: one can look at it in a fight.
    /// </summary>
    public sealed class PathScreen : MonoBehaviour
    {
        public const string Key = "P";
        public RunRewards Rewards;
        /// <summary>Read the key (off in tests and tours that open it through <see cref="Shown"/>).</summary>
        public bool ReadKeys = true;
        public bool Shown;
        /// <summary>The stance of this peer's player now (read each frame from its body or, on a co-op client, from what the host told).</summary>
        public System.Func<Stance> StanceNow;

        /// <summary>Times it was opened (tests).</summary>
        public int Opens { get; private set; }

        void Update()
        {
            if (!ReadKeys || Rewards == null || PlayerInputReader.KeyboardClaimed) return;
            if (PlayerInputReader.Read().PathPressed) Toggle();
        }

        public void Toggle()
        {
            Shown = !Shown;
            if (Shown) Opens++;
        }

        /// <summary>How a step stands for this player.</summary>
        public enum NodeState { Taken, Open, Shut }

        public static NodeState StateOf(UpgradeSpec u, UpgradeSet have, bool coop, bool committed)
        {
            if (have != null && have.Count(u.Id) > 0) return NodeState.Taken;
            return Upgrades.Fits(u, committed, coop) && Upgrades.Open(u, have) && !Upgrades.ShutOut(u, have) ? NodeState.Open : NodeState.Shut;
        }

        /// <summary>The cards of one path, in the table's order (the stance first, the top last).</summary>
        public static IEnumerable<UpgradeSpec> InPath(UpgradePath path)
        {
            foreach (var u in Upgrades.All) if (u.Path == path) yield return u;
        }

        /// <summary>How many steps of this path the player has (the stance counts).</summary>
        public static int StepsTaken(UpgradePath path, UpgradeSet have)
        {
            int n = 0;
            foreach (var u in InPath(path)) if (have != null && have.Count(u.Id) > 0) n++;
            return n;
        }

        // ------------------------------------------------------------------ drawing

        const float CanvasHeight = 720f;
        GUIStyle _title, _head, _node, _small, _hint;
        Texture2D _white;

        void Styles()
        {
            if (_title != null) return;
            _white = Texture2D.whiteTexture;
            var label = GUI.skin.label;
            _title = new GUIStyle(label) { fontSize = 30, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.93f, 0.89f, 0.8f) } };
            _head = new GUIStyle(label) { fontSize = 19, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.08f, 0.07f, 0.07f) } };
            _node = new GUIStyle(label) { fontSize = 16, fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperCenter, wordWrap = true };
            _small = new GUIStyle(label) { fontSize = 12, alignment = TextAnchor.UpperCenter, wordWrap = true };
            _hint = new GUIStyle(label) { fontSize = 15, alignment = TextAnchor.MiddleCenter, wordWrap = true, normal = { textColor = new Color(0.75f, 0.73f, 0.68f) } };
        }

        void Fill(Rect r, Color c)
        {
            var old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, _white);
            GUI.color = old;
        }

        void OnGUI()
        {
            if (!Shown || Rewards == null || Event.current.type != EventType.Repaint) return;
            Styles();
            GUI.depth = -550;
            float scale = Screen.height / CanvasHeight;
            var oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            try { Draw(Screen.width / scale); }
            finally { GUI.matrix = oldMatrix; }
        }

        static readonly UpgradePath[] Columns = { UpgradePath.Duelist, UpgradePath.Brute, UpgradePath.Storm, UpgradePath.Blood };

        void Draw(float width)
        {
            var have = Rewards.Mine.Have;
            bool coop = Rewards.Rules != null && Rewards.Rules.Coop;
            bool committed = CombatSettings.CurrentMode == CombatMode.Committed;
            Fill(new Rect(0f, 0f, width, CanvasHeight), new Color(0f, 0f, 0f, 0.62f));
            GUI.Label(new Rect(0f, 26f, width, 40f), "ПУТЬ БОЙЦА", _title);
            var stance = StanceNow != null ? StanceNow() : Stance.Normal;
            GUI.Label(new Rect(0f, 64f, width, 22f), "Сейчас: " + StanceTuning.Name(stance) + "    (Tab — сменить стойку;  " + Key + " — закрыть)", _hint);

            float cw = 230f, gap = 18f, total = Columns.Length * cw + (Columns.Length - 1) * gap;
            float x0 = Mathf.Round((width - total) / 2f), top = 100f;
            for (int c = 0; c < Columns.Length; c++)
            {
                var path = Columns[c];
                float x = x0 + c * (cw + gap);
                var head = new Rect(x, top, cw, 28f);
                Fill(head, UpgradePaths.Colour(path));
                GUI.Label(head, UpgradePaths.Title(path), _head);
                float y = top + 36f;
                if (path != UpgradePath.Blood)
                {
                    GUI.Label(new Rect(x, top + 28f, cw, 18f), UpgradePaths.Motto(path) + "  ·  " + StepsTaken(path, have) + " / " + Count(path), _hint);
                }
                else GUI.Label(new Rect(x, top + 28f, cw, 18f), UpgradePaths.Motto(path), _hint);
                y += 20f;
                foreach (var u in InPath(path))
                {
                    float h = Node(new Rect(x, y, cw, 0f), u, have, coop, committed);
                    y += h + 8f;
                }
            }
            // The cards of two paths, in a row under the columns.
            float dy = 520f;
            GUI.Label(new Rect(0f, dy - 26f, width, 22f), "Связки двух путей (откроются, когда у вас обе стойки):", _hint);
            var duos = new List<UpgradeSpec>(InPath(UpgradePath.Duo));
            float dw = 300f, dgap = 18f, dtotal = duos.Count * dw + (duos.Count - 1) * dgap, dx = Mathf.Round((width - dtotal) / 2f);
            for (int i = 0; i < duos.Count; i++) Node(new Rect(dx + i * (dw + dgap), dy, dw, 0f), duos[i], have, coop, committed);
        }

        /// <summary>One step: its box, name, line and what opens it; returns its height.</summary>
        float Node(Rect r, UpgradeSpec u, UpgradeSet have, bool coop, bool committed)
        {
            var state = StateOf(u, have, coop, committed);
            int n = have != null ? have.Count(u.Id) : 0;
            string name = u.Name + (u.Max > 1 ? $"  {n}/{u.Max}" : "");
            string line = Capital(u.CardLine);
            string needs = state == NodeState.Shut ? Upgrades.NeedsText(u, have) : "";
            if (state == NodeState.Shut && needs.Length == 0 && !Upgrades.Fits(u, committed, coop)) needs = "не в этом режиме боя";
            float h = 30f + _small.CalcHeight(new GUIContent(line), r.width - 16f) + (needs.Length > 0 ? _small.CalcHeight(new GUIContent(needs), r.width - 16f) + 4f : 0f) + 8f;
            r.height = h;
            var colour = UpgradePaths.Colour(u.Path);
            Fill(r, state == NodeState.Taken ? new Color(colour.r * 0.45f, colour.g * 0.45f, colour.b * 0.45f, 0.97f)
                  : state == NodeState.Open ? new Color(0.14f, 0.13f, 0.13f, 0.95f) : new Color(0.08f, 0.08f, 0.08f, 0.9f));
            if (state == NodeState.Taken) Fill(new Rect(r.x, r.y, 4f, r.height), colour);
            _node.normal.textColor = state == NodeState.Shut ? new Color(0.45f, 0.45f, 0.45f) : new Color(0.96f, 0.93f, 0.86f);
            _small.normal.textColor = state == NodeState.Shut ? new Color(0.42f, 0.42f, 0.42f) : new Color(0.82f, 0.8f, 0.76f);
            GUI.Label(new Rect(r.x + 8f, r.y + 5f, r.width - 16f, 22f), name, _node);
            float lh = _small.CalcHeight(new GUIContent(line), r.width - 16f);
            GUI.Label(new Rect(r.x + 8f, r.y + 28f, r.width - 16f, lh), line, _small);
            if (needs.Length > 0)
            {
                _small.normal.textColor = new Color(0.75f, 0.55f, 0.35f);
                GUI.Label(new Rect(r.x + 8f, r.y + 32f + lh, r.width - 16f, h - lh - 34f), needs, _small);
            }
            return h;
        }

        static int Count(UpgradePath path)
        {
            int n = 0;
            foreach (var _ in InPath(path)) n++;
            return n;
        }

        static string Capital(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
    }
}
