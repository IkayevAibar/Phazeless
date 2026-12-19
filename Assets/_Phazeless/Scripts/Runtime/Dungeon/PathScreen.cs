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
        GUIStyle _title, _head, _node, _small, _hint, _line;
        Texture2D _white;

        void Styles()
        {
            if (_title != null) return;
            _white = Texture2D.whiteTexture;
            var label = GUI.skin.label;
            _title = new GUIStyle(label) { fontSize = 30, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.93f, 0.89f, 0.8f) } };
            _head = new GUIStyle(label) { fontSize = 19, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.08f, 0.07f, 0.07f) } };
            _node = new GUIStyle(label) { fontSize = 16, fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperCenter, wordWrap = true };
            _small = new GUIStyle(label) { fontSize = 12, alignment = TextAnchor.UpperCenter, wordWrap = false, clipping = TextClipping.Clip };
            _line = new GUIStyle(label) { fontSize = 15, alignment = TextAnchor.UpperLeft, wordWrap = true };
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
            GUI.depth = -550; // on every event, or IMGUI does not order it over the bars over heads
            if (!Shown || Rewards == null || Event.current.type != EventType.Repaint) return;
            Styles();
            float scale = Screen.height / CanvasHeight;
            _mouse = Event.current.mousePosition / scale;
            var oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            try { Draw(Screen.width / scale); }
            finally { GUI.matrix = oldMatrix; }
        }

        static readonly UpgradePath[] Columns = { UpgradePath.Duelist, UpgradePath.Brute, UpgradePath.Storm, UpgradePath.Blood };
        const float NodeHeight = 46f, NodeGap = 6f;
        Vector2 _mouse;
        UpgradeSpec _pointed;

        void Draw(float width)
        {
            var have = Rewards.Mine.Have;
            bool coop = Rewards.Rules != null && Rewards.Rules.Coop;
            bool committed = CombatSettings.CurrentMode == CombatMode.Committed;
            _pointed = null;
            Fill(new Rect(0f, 0f, width, CanvasHeight), new Color(0f, 0f, 0f, 0.72f));
            GUI.Label(new Rect(0f, 22f, width, 40f), "ПУТЬ БОЙЦА", _title);
            var stance = StanceNow != null ? StanceNow() : Stance.Normal;
            GUI.Label(new Rect(0f, 60f, width, 22f), "Сейчас: " + StanceTuning.Name(stance) + "    (Tab — сменить стойку;  " + Key + " — закрыть;  наведите на карточку — что она делает)", _hint);

            float cw = 230f, gap = 18f, total = Columns.Length * cw + (Columns.Length - 1) * gap;
            float x0 = Mathf.Round((width - total) / 2f), top = 92f;
            for (int c = 0; c < Columns.Length; c++)
            {
                var path = Columns[c];
                float x = x0 + c * (cw + gap);
                var head = new Rect(x, top, cw, 28f);
                Fill(head, UpgradePaths.Colour(path));
                GUI.Label(head, UpgradePaths.Title(path), _head);
                string motto = UpgradePaths.Motto(path);
                if (path != UpgradePath.Blood) motto += "  ·  " + StepsTaken(path, have) + " / " + Count(path);
                GUI.Label(new Rect(x, top + 29f, cw, 18f), motto, _hint);
                float y = top + 52f;
                foreach (var u in InPath(path))
                {
                    Node(new Rect(x, y, cw, NodeHeight), u, have, coop, committed);
                    y += NodeHeight + NodeGap;
                }
            }
            // The cards of two paths, in a row under the columns (the longest column has five).
            float dy = top + 52f + 5f * (NodeHeight + NodeGap) + 26f;
            GUI.Label(new Rect(0f, dy - 24f, width, 22f), "Связки двух путей — откроются, когда у вас обе стойки:", _hint);
            var duos = new List<UpgradeSpec>(InPath(UpgradePath.Duo));
            float dw = 300f, dgap = 18f, dtotal = duos.Count * dw + (duos.Count - 1) * dgap, dx = Mathf.Round((width - dtotal) / 2f);
            for (int i = 0; i < duos.Count; i++) Node(new Rect(dx + i * (dw + dgap), dy, dw, NodeHeight), duos[i], have, coop, committed);

            // What the card under the mouse does, in full (with nothing pointed at: the stance one is in).
            var shown = _pointed ?? StanceCard(stance);
            if (shown != null)
            {
                var panel = new Rect(Mathf.Round((width - 760f) / 2f), dy + NodeHeight + 12f, 760f, 82f);
                Fill(panel, new Color(0.1f, 0.09f, 0.09f, 0.95f));
                Fill(new Rect(panel.x, panel.y, 4f, panel.height), UpgradePaths.Colour(shown.Path));
                _node.normal.textColor = new Color(0.96f, 0.93f, 0.86f);
                GUI.Label(new Rect(panel.x + 12f, panel.y + 6f, panel.width - 24f, 22f), shown.Name + "  —  " + UpgradePaths.Word(shown.Path) + RewardScreen.StepWord(shown), _node);
                _line.normal.textColor = new Color(0.85f, 0.83f, 0.78f);
                string needs = StateOf(shown, have, coop, committed) == NodeState.Shut ? Upgrades.NeedsText(shown, have) : "";
                GUI.Label(new Rect(panel.x + 12f, panel.y + 30f, panel.width - 24f, panel.height - 34f), Capital(shown.CardLine) + (needs.Length > 0 ? "\n" + Capital(needs) : ""), _line);
            }
        }

        /// <summary>What a shut step needs, short enough for one line of a node (the panel says it in full).</summary>
        public static string ShortNeeds(UpgradeSpec u, UpgradeSet have)
        {
            int missing = 0;
            string first = null;
            if (u.Needs != null)
                foreach (var id in u.Needs)
                    if (have == null || have.Count(id) == 0) { missing++; first ??= Upgrades.Of(id).Name; }
            if (missing > 1) return "нужны обе стойки";
            if (missing == 1) return "нужна «" + first + "»";
            return Upgrades.NeedsText(u, have).Length > 0 ? "нужен ещё шаг этого пути" : "";
        }

        static UpgradeSpec StanceCard(Stance s)
        {
            foreach (var u in Upgrades.All) if (u.Opens == s && s != Stance.Normal) return u;
            return null;
        }

        /// <summary>One step: its box, its name, and a short line (taken, open, or what it needs).</summary>
        void Node(Rect r, UpgradeSpec u, UpgradeSet have, bool coop, bool committed)
        {
            var state = StateOf(u, have, coop, committed);
            int n = have != null ? have.Count(u.Id) : 0;
            string name = u.Name + (u.Max > 1 ? $"  {n}/{u.Max}" : "");
            string step = RewardScreen.StepWord(u).Replace(" · ", "");
            string line = state == NodeState.Taken ? "взято" : state == NodeState.Open ? "можно взять у алтаря" : ShortNeeds(u, have);
            if (state == NodeState.Shut && line.Length == 0) line = !Upgrades.Fits(u, committed, coop) ? "не в этом режиме боя" : "закрыто";
            if (step.Length > 0) line = step + "  ·  " + line;
            bool pointed = r.Contains(_mouse);
            if (pointed) _pointed = u;
            var colour = UpgradePaths.Colour(u.Path);
            Fill(r, state == NodeState.Taken ? new Color(colour.r * 0.45f, colour.g * 0.45f, colour.b * 0.45f, 0.97f)
                  : state == NodeState.Open ? new Color(0.16f, 0.15f, 0.15f, 0.95f) : new Color(0.07f, 0.07f, 0.07f, 0.92f));
            if (state == NodeState.Taken) Fill(new Rect(r.x, r.y, 4f, r.height), colour);
            if (pointed) Frame(r, new Color(0.95f, 0.9f, 0.75f));
            _node.normal.textColor = state == NodeState.Shut ? new Color(0.5f, 0.5f, 0.5f) : new Color(0.96f, 0.93f, 0.86f);
            _small.normal.textColor = state == NodeState.Shut ? new Color(0.78f, 0.58f, 0.38f) : state == NodeState.Taken ? new Color(0.9f, 0.88f, 0.8f) : new Color(0.7f, 0.85f, 0.7f);
            GUI.Label(new Rect(r.x + 8f, r.y + 4f, r.width - 16f, 22f), name, _node);
            GUI.Label(new Rect(r.x + 6f, r.y + 26f, r.width - 12f, 18f), line, _small);
        }

        void Frame(Rect r, Color c)
        {
            Fill(new Rect(r.x, r.y, r.width, 1f), c);
            Fill(new Rect(r.x, r.yMax - 1f, r.width, 1f), c);
            Fill(new Rect(r.x, r.y, 1f, r.height), c);
            Fill(new Rect(r.xMax - 1f, r.y, 1f, r.height), c);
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
