using System.Collections.Generic;
using System.Globalization;
using Phazeless.AI;
using Phazeless.Combat;
using Phazeless.Core;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// What the run shows on screen besides the floor line (IMGUI, on a 720 pixel high canvas
    /// scaled to the screen, like the menu): the boss's name and health bar while one is about;
    /// that you or a friend is down, and how far a raise has come; and the end of the run, won or
    /// lost, with its numbers and the buttons. Russian, as all that players read.
    ///
    /// It only reads <see cref="RunRules"/> (on a co-op client what the host told it) and the
    /// characters in the scene; the buttons ask: a new run (<see cref="RunRules.AskForNewRun"/>,
    /// alone or as the host), the main menu (<see cref="LeaveToMenu"/>, set by the game's menu).
    /// </summary>
    [DefaultExecutionOrder(60)]
    public sealed class RunScreen : MonoBehaviour
    {
        /// <summary>The key that raises a friend who is down, for what is written (PlayerInputReader reads it).</summary>
        public const string RaiseKey = "V";

        /// <summary>Leaves the game for the main menu (ending a co-op session first). Set by the menu's shell; null: the first scene of the build is loaded.</summary>
        public static System.Action LeaveToMenu;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => LeaveToMenu = null;

        public RunRules Rules;
        /// <summary>The run's rewards: the end screen lists what this player took. Null: no list.</summary>
        public RunRewards Rewards;
        /// <summary>This screen's own character (the one the camera follows), alive or down.</summary>
        public System.Func<Health> Me;
        /// <summary>True on a co-op client: the host begins the next run, this one waits (and may leave).</summary>
        public System.Func<bool> WaitsForHost = () => false;
        /// <summary>The run's log file, shown in small type at the bottom of the end screen (null: none).</summary>
        public System.Func<string> LogPath;
        /// <summary>The end screen's buttons are shown (they are while a person plays; tests press them through the methods).</summary>
        public bool ShowButtons = true;

        /// <summary>Times the end screen's buttons were pressed (for tests and the log).</summary>
        public int NewRunsAsked { get; private set; }
        public int LeavesAsked { get; private set; }

        const float CanvasHeight = 720f;
        GUIStyle _big, _title, _line, _small, _button, _marker, _bossName;
        Texture2D _white;
        readonly List<Health> _down = new List<Health>();

        /// <summary>Players are called by their slot: "Игрок 1" is the host.</summary>
        public static string PlayerName(int slot) => "Игрок " + (slot + 1).ToString(CultureInfo.InvariantCulture);

        int SlotOf(Health h) => Rules != null && Rules.SlotOf != null && h != null ? Mathf.Clamp(Rules.SlotOf(h), 0, RunRecord.Slots - 1) : 0;

        /// <summary>The end screen is up (the run is over).</summary>
        public bool EndShown => Rules != null && Rules.IsOver && Rules.Run != null && Rules.Run.Layout != null;

        void Update()
        {
            // While the run's end is on screen the game has none of the input: a click on a button is no blow.
            if (EndShown) PlayerInputReader.ClaimEverything();
        }

        /// <summary>The end screen's "new run", as a press of it.</summary>
        public void PressNewRun()
        {
            if (!EndShown || WaitsForHost()) return;
            NewRunsAsked++;
            DungeonRun.Log("end screen: new run");
            Rules.AskForNewRun();
        }

        /// <summary>The end screen's "main menu", as a press of it.</summary>
        public void PressMainMenu()
        {
            LeavesAsked++;
            DungeonRun.Log("end screen: main menu");
            if (LeaveToMenu != null) LeaveToMenu();
            else if (SceneManager.sceneCountInBuildSettings > 0) SceneManager.LoadScene(0);
        }

        // ------------------------------------------------------------------ words

        /// <summary>m:ss</summary>
        public static string Clock(float seconds)
        {
            int s = Mathf.Max(0, Mathf.FloorToInt(seconds));
            return (s / 60).ToString(CultureInfo.InvariantCulture) + ":" + (s % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        /// <summary>What put this player down last, in words.</summary>
        public static string CauseText(PlayerRunStats p)
        {
            switch (p.Cause)
            {
                case DownCause.Enemy: return Enemies.Of(p.KillerKind).Title;
                case DownCause.Player: return p.KillerSlot >= 0 ? PlayerName(p.KillerSlot) : "другой игрок";
                case DownCause.Other: return "падение или что-то без удара";
                default: return "—";
            }
        }

        /// <summary>The lines of the end screen above the table and the buttons (for tests too).</summary>
        public List<string> EndLines()
        {
            var r = Rules.Record;
            var lines = new List<string>();
            var me = Me?.Invoke();
            int mine = SlotOf(me);
            lines.Add($"Этаж: {r.FloorReached} из {r.Floors}");
            if (Rules.Run != null && CombatSettings.CurrentMode == CombatMode.Committed) lines.Add("Сложность: " + DifficultyTable.Title(Rules.Run.Level));
            lines.Add("Время: " + Clock(r.Seconds));
            if (Rules.Coop) lines.Add($"Убито врагов: {r.TotalKills} (вами — {r.Players[mine].Kills})");
            else lines.Add($"Убито врагов: {r.Players[mine].Kills}");
            if (r.Phase == RunPhase.Lost && r.Players[mine].Cause != DownCause.None) lines.Add("Что вас убило: " + CauseText(r.Players[mine]));
            lines.Add("Зерно: " + r.Seed.ToString(CultureInfo.InvariantCulture));
            return lines;
        }

        /// <summary>
        /// What this player took in the run, as the end screen says it ("Взято: Крепость ×2,
        /// Перевязка; снаряжение: булава"); empty if nothing (or no rewards).
        /// </summary>
        public string TakenText()
        {
            if (Rewards == null || !Rewards.RewardsOn) return "";
            var mine = Rewards.Mine;
            var parts = new List<string>();
            foreach (var (spec, n) in mine.Have.Taken()) parts.Add(spec.Name + (n > 1 ? " ×" + n.ToString(CultureInfo.InvariantCulture) : ""));
            if (mine.Heals > 0) parts.Add("Перевязка" + (mine.Heals > 1 ? " ×" + mine.Heals.ToString(CultureInfo.InvariantCulture) : ""));
            string text = parts.Count > 0 ? string.Join(", ", parts) : "";
            if (mine.Gear.Count > 0)
            {
                var gear = new List<string>();
                foreach (var g in mine.Gear) gear.Add(ItemWords.Of(g));
                text += (text.Length > 0 ? "; снаряжение: " : "Снаряжение: ") + string.Join(", ", gear);
            }
            return text.Length > 0 ? "Взято: " + text : "Наград не взято.";
        }

        // ------------------------------------------------------------------ drawing

        void Styles()
        {
            if (_big != null) return;
            _white = Texture2D.whiteTexture;
            var label = GUI.skin.label;
            _big = new GUIStyle(label) { fontSize = 44, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.93f, 0.89f, 0.8f) } };
            _title = new GUIStyle(label) { fontSize = 22, alignment = TextAnchor.MiddleCenter, wordWrap = true, normal = { textColor = new Color(0.85f, 0.82f, 0.76f) } };
            _line = new GUIStyle(label) { fontSize = 21, alignment = TextAnchor.MiddleLeft, normal = { textColor = new Color(0.9f, 0.88f, 0.84f) } };
            _small = new GUIStyle(label) { fontSize = 17, alignment = TextAnchor.MiddleCenter, wordWrap = true, normal = { textColor = new Color(0.75f, 0.73f, 0.68f) } };
            _button = new GUIStyle(label) { fontSize = 23, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.95f, 0.93f, 0.88f) } };
            _marker = new GUIStyle(label) { fontSize = 17, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(1f, 0.55f, 0.35f) } };
            _bossName = new GUIStyle(label) { fontSize = 22, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.95f, 0.85f, 0.7f) } };
        }

        void Fill(Rect r, Color c)
        {
            var old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, _white);
            GUI.color = old;
        }

        void Shadowed(Rect r, string text, GUIStyle style)
        {
            var old = style.normal.textColor;
            style.normal.textColor = new Color(0f, 0f, 0f, 0.85f);
            GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, style);
            style.normal.textColor = old;
            GUI.Label(r, text, style);
        }

        void Bar(Rect r, float fraction, Color fill)
        {
            Fill(r, new Color(0f, 0f, 0f, 0.7f));
            Fill(new Rect(r.x + 2f, r.y + 2f, Mathf.Max(0f, (r.width - 4f) * Mathf.Clamp01(fraction)), r.height - 4f), fill);
        }

        void OnGUI()
        {
            if (Rules == null || Rules.Run == null || Rules.Run.Layout == null) return;
            Styles();
            GUI.depth = -500; // over the game's other overlays, under the pause menu
            float scale = Screen.height / CanvasHeight;
            var oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            float width = Screen.width / scale;
            try
            {
                if (EndShown) DrawEnd(width);
                else
                {
                    DrawBoss(width);
                    DrawDown(width, scale);
                }
            }
            finally { GUI.matrix = oldMatrix; }
        }

        /// <summary>The boss of this floor, if it is about: in a room that is awake, or hurt.</summary>
        public Health Boss()
        {
            var run = Rules.Run;
            if (!run.IsBossFloor) return null;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (h == null || h.gameObject.scene != gameObject.scene || h.Ragdoll == null || !h.Ragdoll.Enemy.HasValue || !Enemies.Of(h.Ragdoll.Enemy.Value).IsBoss) continue;
                if (run.IsAwake(run.Layout.BossRoom) || h.Current < h.MaxHealth || h.IsDead) return h;
            }
            return null;
        }

        void DrawBoss(float width)
        {
            var boss = Boss();
            if (boss == null) return;
            var spec = Enemies.Of(boss.Ragdoll.Enemy.Value);
            float w = Mathf.Min(560f, width - 80f), x = (width - w) / 2f, y = 24f;
            Shadowed(new Rect(x, y, w, 30f), spec.Title + (boss.IsDead ? " повержен" : BossPhaseText(boss)), _bossName);
            if (!boss.HasTwoPools)
            {
                Bar(new Rect(x, y + 32f, w, 18f), boss.MaxHealth > 0f ? boss.Current / boss.MaxHealth : 0f, new Color(0.72f, 0.12f, 0.1f));
                return;
            }
            // Two pools, and it dies when either is empty (a thin blue line under the red one was read as
            // a part of the red: it died "with a third of its health left"). Two equal bars, each with its
            // name and number; the one nearer its end is marked.
            float wounds = boss.MaxHealth > 0f ? boss.Wounds / boss.MaxHealth : 0f, daze = boss.MaxHealth > 0f ? boss.Daze / boss.MaxHealth : 0f;
            BossBar(new Rect(x, y + 32f, w, 20f), "Раны (режущее, колющее)", wounds, boss.Wounds, new Color(0.72f, 0.12f, 0.1f), wounds <= daze);
            BossBar(new Rect(x, y + 55f, w, 20f), "Оглушение (дробящее)", daze, boss.Daze, new Color(0.3f, 0.55f, 0.95f), daze < wounds);
            Shadowed(new Rect(x, y + 76f, w, 22f), "погибнет, когда кончится любая из двух полос", _small);
        }

        void BossBar(Rect r, string name, float fraction, float left, Color fill, bool nearer)
        {
            Bar(r, fraction, fill);
            var text = name + ": " + Mathf.CeilToInt(Mathf.Max(0f, left)).ToString(CultureInfo.InvariantCulture) + (nearer && fraction < 0.999f ? "  ◄ ближе к концу" : "");
            Shadowed(new Rect(r.x + 6f, r.y - 2f, r.width - 12f, r.height + 4f), text, _small);
        }

        /// <summary>What the boss is doing, after its name: its second phase.</summary>
        static string BossPhaseText(Health boss)
        {
            var brain = boss.GetComponent<SkeletonBrain>();
            return brain != null && brain.PhaseTwo ? " — в ярости" : "";
        }

        float RaiseShownFor(int downSlot, out int raiser)
        {
            raiser = -1;
            foreach (var r in Rules.Raises)
                if (r.DownSlot == downSlot) { raiser = r.RaiserSlot; return r.Progress; }
            return -1f;
        }

        void DrawDown(float width, float scale)
        {
            var me = Me?.Invoke();
            int mine = SlotOf(me);
            _down.Clear();
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (h != null && h.isActiveAndEnabled && h.IsDead && h.Faction == Faction.Players && h.gameObject.scene == gameObject.scene && h != me) _down.Add(h);
            }

            // Friends who are down: a mark over each, and how far its raise has come.
            var cam = Camera.main;
            foreach (var h in _down)
            {
                int slot = SlotOf(h);
                float p = RaiseShownFor(slot, out _);
                if (cam != null && h.Ragdoll != null && h.Ragdoll.Pelvis != null)
                {
                    var sp = cam.WorldToScreenPoint(h.Ragdoll.Pelvis.position + Vector3.up * 1.6f); // above its health bar
                    if (sp.z > 0f)
                    {
                        var at = new Vector2(sp.x / scale, (Screen.height - sp.y) / scale);
                        Shadowed(new Rect(at.x - 120f, at.y - 34f, 240f, 22f), "▼ " + PlayerName(slot) + " без сознания", _marker);
                        if (p >= 0f) Bar(new Rect(at.x - 60f, at.y - 10f, 120f, 12f), p, new Color(0.4f, 0.85f, 0.4f));
                    }
                }
            }
            float y = 90f;
            foreach (var h in _down)
            {
                int slot = SlotOf(h);
                float p = RaiseShownFor(slot, out int raiser);
                string text = p >= 0f
                    ? $"{PlayerName(raiser)} поднимает: {PlayerName(slot)} — {Mathf.RoundToInt(p * 100f)} %"
                    : $"{PlayerName(slot)} без сознания — подойдите и держите {RaiseKey}";
                if (p >= 0f && raiser == mine && me != null) text = $"Вы поднимаете: {PlayerName(slot)} — {Mathf.RoundToInt(p * 100f)} %";
                Shadowed(new Rect(0f, y, width, 26f), text, _title);
                y += 28f;
            }

            if (me == null || !me.IsDead) return;
            // You are down.
            Fill(new Rect(0f, 0f, width, CanvasHeight), new Color(0.25f, 0f, 0f, 0.28f));
            bool coop = Rules.Coop;
            // High on the screen: the body lies in the middle of it, where the camera looks.
            const float top = CanvasHeight * 0.2f;
            Shadowed(new Rect(0f, top, width, 60f), coop ? "ВЫ БЕЗ СОЗНАНИЯ" : "ВЫ ПОГИБЛИ", _big);
            string sub;
            float mp = RaiseShownFor(mine, out int myRaiser);
            if (!coop) sub = "Забег окончен.";
            else if (mp >= 0f) sub = $"Вас поднимает {PlayerName(myRaiser)}: {Mathf.RoundToInt(mp * 100f)} %";
            else if (Rules.AllDownFor > 0f) sub = "Без сознания все: забег окончен.";
            else sub = $"Друг может поднять вас: подойти и держать {RaiseKey}.";
            Shadowed(new Rect(0f, top + 62f, width, 30f), sub, _title);
            if (coop && mp >= 0f) Bar(new Rect(width / 2f - 150f, top + 98f, 300f, 16f), mp, new Color(0.4f, 0.85f, 0.4f));
        }

        void DrawEnd(float width)
        {
            var r = Rules.Record;
            Fill(new Rect(0f, 0f, width, CanvasHeight), new Color(0f, 0f, 0f, 0.72f));
            bool won = r.Phase == RunPhase.Won;
            float panelW = 640f, x = Mathf.Round((width - panelW) / 2f), y = 60f;
            Shadowed(new Rect(0f, y, width, 60f), won ? "ПОБЕДА" : "ЗАБЕГ ОКОНЧЕН", _big);
            y += 62f;
            string sub = won ? $"{Enemies.Boss.Title} повержен." : Rules.Coop ? "Все игроки без сознания." : "Вы погибли. Всё найденное потеряно.";
            Shadowed(new Rect(0f, y, width, 28f), sub, _title);
            y += 44f;

            var lines = EndLines();
            int rows = Rules.Coop ? CountPresent(r) + 1 : 0;
            float panelH = lines.Count * 30f + (rows > 0 ? rows * 28f + 14f : 0f) + 20f;
            Fill(new Rect(x - 12f, y - 8f, panelW + 24f, panelH), new Color(0.09f, 0.085f, 0.09f, 0.92f));
            foreach (var line in lines)
            {
                GUI.Label(new Rect(x + 16f, y, panelW - 32f, 30f), line, _line);
                y += 30f;
            }
            if (rows > 0)
            {
                y += 10f;
                Row(x, y, "", "убил", "поднял", "падал", true);
                y += 28f;
                var me = Me?.Invoke();
                int mine = SlotOf(me);
                for (int s = 0; s < RunRecord.Slots; s++)
                {
                    var p = r.Players[s];
                    if (!p.Present) continue;
                    Row(x, y, PlayerName(s) + (s == 0 ? " (хост)" : "") + (s == mine && me != null ? " — вы" : ""), p.Kills.ToString(CultureInfo.InvariantCulture), p.Raises.ToString(CultureInfo.InvariantCulture), p.Downs.ToString(CultureInfo.InvariantCulture), false);
                    y += 28f;
                }
            }
            string taken = TakenText();
            if (taken.Length > 0)
            {
                y += 6f;
                float th = _small.CalcHeight(new GUIContent(taken), panelW);
                Fill(new Rect(x - 12f, y - 4f, panelW + 24f, th + 8f), new Color(0.09f, 0.085f, 0.09f, 0.92f));
                GUI.Label(new Rect(x, y, panelW, th), taken, _small);
                y += th + 4f;
            }
            y = Mathf.Max(y + 30f, 470f);
            string log = LogPath?.Invoke();
            if (!string.IsNullOrEmpty(log)) GUI.Label(new Rect(16f, CanvasHeight - 62f, width - 32f, 28f), "Журнал забега: " + log, _small); // (above the hint under the buttons)

            bool waits = WaitsForHost();
            if (waits)
            {
                Shadowed(new Rect(0f, y, width, 28f), "Ждём, пока хост начнёт новый забег…", _title);
                y += 40f;
            }
            else if (Rules.Coop)
            {
                Shadowed(new Rect(0f, y - 4f, width, 24f), "Новый забег начнётся у всех в этой игре.", _small);
                y += 26f;
            }
            if (!ShowButtons) return;
            float bw = 300f, bh = 46f;
            if (!waits)
            {
                if (Button(new Rect((width - bw) / 2f, y, bw, bh), "Новый забег", true)) PressNewRun();
                y += bh + 10f;
            }
            if (Button(new Rect((width - bw) / 2f, y, bw, bh), "Главное меню", waits)) PressMainMenu();
            Shadowed(new Rect(0f, CanvasHeight - 40f, width, 24f), waits ? "Enter — главное меню" : "Enter — новый забег", _small);

            var e = Event.current;
            if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
            {
                e.Use();
                if (waits) PressMainMenu();
                else PressNewRun();
            }
        }

        static int CountPresent(RunRecord r)
        {
            int n = 0;
            foreach (var p in r.Players) if (p.Present) n++;
            return n;
        }

        void Row(float x, float y, string who, string kills, string raises, string downs, bool head)
        {
            var style = head ? _small : _line;
            GUI.Label(new Rect(x + 16f, y, 330f, 28f), who, style);
            GUI.Label(new Rect(x + 350f, y, 90f, 28f), kills, style);
            GUI.Label(new Rect(x + 440f, y, 90f, 28f), raises, style);
            GUI.Label(new Rect(x + 530f, y, 90f, 28f), downs, style);
        }

        bool Button(Rect r, string text, bool first)
        {
            var e = Event.current;
            bool over = r.Contains(e.mousePosition);
            Fill(r, over ? new Color(0.62f, 0.42f, 0.2f, 0.75f) : new Color(0.2f, 0.18f, 0.16f, 0.95f));
            Fill(new Rect(r.x, r.y, 5f, r.height), first || over ? new Color(0.98f, 0.78f, 0.4f) : new Color(0.5f, 0.45f, 0.38f));
            GUI.Label(r, text, _button);
            if (e.type == EventType.MouseDown && e.button == 0 && over)
            {
                e.Use();
                return true;
            }
            return false;
        }
    }
}
