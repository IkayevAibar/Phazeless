using System.Collections.Generic;
using Phazeless.Combat;
using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// The rewards on screen (IMGUI on the 720 pixel canvas, in the menu's style; Russian): a
    /// short prompt at an altar where this peer's player has something to take, and the three
    /// cards. Standing there, the pick-up key (G) opens them: the key is this screen's while the
    /// altar is in reach (<see cref="PlayerInputReader.ClaimTakeKey"/>), so it does not also pick
    /// up an item lying next to it. A card is taken with the mouse or with 1, 2, 3; Esc or G closes
    /// the cards without taking anything, and they can be opened again at the altar, or left for
    /// good by walking on (the offer goes with the floor).
    ///
    /// While the cards are open the game has none of the input (<see cref="PlayerInputReader.ClaimEverything"/>,
    /// as under the pause menu: a click on a card is no blow, and 1 2 3 choose no weapon). Alone
    /// they stop the game (time scale 0, sounds paused) until they close; in co-op the world goes on,
    /// and they close by themselves if the player is put down or the offer goes. Everything is asked
    /// of <see cref="RunRewards"/>, which decides or sends the choice to the host.
    /// </summary>
    [DefaultExecutionOrder(-50)] // before ItemHands and PlayerController: the claims are made before they read the keys
    public sealed class RewardScreen : MonoBehaviour
    {
        /// <summary>The step of its path a card is, after the path's word ("" for blood and the cards of two paths).</summary>
        public static string StepWord(UpgradeSpec spec) =>
            spec.Path == UpgradePath.Blood || spec.Path == UpgradePath.Duo ? "" : spec.Opens != Phazeless.Combat.Stance.Normal ? " · стойка" : spec.Tier == 3 ? " · вершина" : " · шаг 2";

        public const string OpenKey = ItemHands.TakeKey;

        public RunRewards Rewards;
        /// <summary>Draw the prompt and the cards (off in tests that only drive the model).</summary>
        public bool Draw = true;
        /// <summary>Read the keys (off: tests open and choose through the methods).</summary>
        public bool ReadKeys = true;

        /// <summary>The room whose cards are open; -1: none.</summary>
        public int OpenRoom { get; private set; } = -1;
        public bool IsOpen => OpenRoom >= 0;
        /// <summary>The cards stopped the game (alone), and will let it go on when they close.</summary>
        public bool StoppedTheWorld { get; private set; }
        /// <summary>The room whose altar is in reach with something to take (-1: none), as of this frame.</summary>
        public int InReach { get; private set; } = -1;
        public int Opens { get; private set; }
        /// <summary>What happened to the last choice made here (None: given, or sent to the host).</summary>
        public RewardRefusal LastAnswer { get; private set; }

        RunRules Rules => Rewards != null ? Rewards.Rules : null;
        bool Coop => Rules != null && Rules.Coop;

        void Update()
        {
            if (Rewards == null) return;
            InReach = -1;
            if (IsOpen)
            {
                if (ShouldClose()) { Close(); return; }
                PlayerInputReader.ClaimEverything();
                HoldTheWorld();
                if (!ReadKeys) return;
                var raw = PlayerInputReader.ReadRaw();
                if (raw.EscapePressed || raw.TakePressed) { Close(); return; }
                if (raw.LoadoutPressed >= 1 && raw.LoadoutPressed <= RewardDefaults.CardsPerOffer) Pick(raw.LoadoutPressed - 1);
                return;
            }
            // Something else has all of the input (the pause menu, the end screen): no prompt, no key.
            if (PlayerInputReader.EverythingClaimed) return;
            InReach = Rewards.OfferInReach();
            if (InReach < 0) return;
            PlayerInputReader.ClaimTakeKey();
            if (ReadKeys && PlayerInputReader.ReadRaw().TakePressed && !PlayerInputReader.KeyboardClaimed) Open(InReach);
        }

        bool ShouldClose()
        {
            var run = Rewards.Run;
            if (run == null || run.Layout == null || (Rules != null && Rules.IsOver)) return true;
            var offer = Rewards.Mine.In(OpenRoom);
            if (offer == null || !offer.Open) return true;
            var me = Rewards.Me?.Invoke();
            if (me == null || me.IsDead) return true;
            // In co-op the world goes on: one who was pushed away from the altar is no longer at it.
            return Coop && !Rewards.AtAltar(me, OpenRoom, 1f);
        }

        /// <summary>Open the cards of this room (the player stands at its altar with an offer to take). False if there is nothing to open.</summary>
        public bool Open(int room)
        {
            if (Rewards == null) return false;
            var offer = Rewards.Mine.In(room);
            if (offer == null || !offer.Open) return false;
            OpenRoom = room;
            Opens++;
            DungeonRun.Log($"reward cards open room={room} slot={Rewards.LocalSlot} cards={string.Join(",", offer.Cards)}");
            PlayerInputReader.ClaimEverything();
            HoldTheWorld();
            return true;
        }

        /// <summary>Take card <paramref name="index"/> (0 the first). The cards close if it was given or sent.</summary>
        public RewardRefusal Pick(int index)
        {
            if (!IsOpen) return RewardRefusal.NoOffer;
            int room = OpenRoom;
            // One of which no more can be had: the cards stay open, for another.
            var offer = Rewards.Mine.In(room);
            if (offer != null && index >= 0 && index < offer.Cards.Count && Rewards.Mine.Have.AtLimit(offer.Cards[index]))
                return LastAnswer = RewardRefusal.AtLimit;
            // Time first: a piece of gear is handed over in a physics step.
            Close();
            LastAnswer = Rewards.Ask(room, index);
            return LastAnswer;
        }

        public void Close()
        {
            if (!IsOpen) return;
            DungeonRun.Log($"reward cards closed room={OpenRoom}");
            OpenRoom = -1;
            LetTheWorldGo();
            // The press that closed them (a click on a card) is the cards' until it is let go.
            PlayerInputReader.ClaimPointer();
        }

        void HoldTheWorld()
        {
            bool stop = RewardDefaults.CardsPauseAlone && !Coop;
            if (stop && (!StoppedTheWorld || Time.timeScale != 0f))
            {
                StoppedTheWorld = true;
                Time.timeScale = 0f;
                AudioListener.pause = true;
            }
            else if (!stop && StoppedTheWorld) LetTheWorldGo(); // a session began under the cards
        }

        void LetTheWorldGo()
        {
            if (!StoppedTheWorld) return;
            StoppedTheWorld = false;
            Time.timeScale = 1f;
            AudioListener.pause = false;
        }

        void OnDisable()
        {
            OpenRoom = -1;
            LetTheWorldGo();
        }

        void OnDestroy() => LetTheWorldGo();

        // ------------------------------------------------------------------ drawing

        const float CanvasHeight = 720f;
        GUIStyle _title, _prompt, _number, _name, _kind, _tag, _line, _hint, _list;
        Texture2D _white;

        void Styles()
        {
            if (_title != null) return;
            _white = Texture2D.whiteTexture;
            var label = GUI.skin.label;
            _title = new GUIStyle(label) { fontSize = 34, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.93f, 0.89f, 0.8f) } };
            _prompt = new GUIStyle(label) { fontSize = 20, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(1f, 0.88f, 0.5f) } };
            _number = new GUIStyle(label) { fontSize = 22, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.12f, 0.1f, 0.08f) } };
            _name = new GUIStyle(label) { fontSize = 25, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = true, normal = { textColor = new Color(0.95f, 0.92f, 0.85f) } };
            _kind = new GUIStyle(label) { fontSize = 15, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.98f, 0.78f, 0.4f) } };
            _tag = new GUIStyle(label) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.08f, 0.07f, 0.07f) } };
            _line = new GUIStyle(label) { fontSize = 19, alignment = TextAnchor.UpperCenter, wordWrap = true, normal = { textColor = new Color(0.88f, 0.86f, 0.82f) } };
            _hint = new GUIStyle(label) { fontSize = 16, alignment = TextAnchor.MiddleCenter, wordWrap = true, normal = { textColor = new Color(0.7f, 0.68f, 0.64f) } };
            _list = new GUIStyle(label) { fontSize = 16, alignment = TextAnchor.UpperCenter, wordWrap = true, normal = { textColor = new Color(0.78f, 0.76f, 0.72f) } };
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

        /// <summary>What a card's kind is called on it.</summary>
        public static string KindWord(RewardKind kind) =>
            kind == RewardKind.Heal ? "лечение" : kind == RewardKind.Upgrade ? "улучшение до конца забега" : kind == RewardKind.Gear ? "снаряжение" : "";

        /// <summary>The prompt at an altar.</summary>
        public const string PromptText = "[" + OpenKey + "] Награда: выбрать одну из трёх";

        void OnGUI()
        {
            if (!Draw || Rewards == null) return;
            Styles();
            GUI.depth = -600; // over the run's screen, under the pause menu
            float scale = Screen.height / CanvasHeight;
            var oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            float width = Screen.width / scale;
            try
            {
                if (IsOpen) DrawCards(width);
                else if (InReach >= 0) DrawPrompt(width, scale);
            }
            finally { GUI.matrix = oldMatrix; }
        }

        void DrawPrompt(float width, float scale)
        {
            if (Event.current.type != EventType.Repaint) return;
            var cam = Camera.main;
            var altar = Rewards.AltarIn(InReach);
            var content = new GUIContent(PromptText);
            var size = _prompt.CalcSize(content) + new Vector2(24f, 10f);
            Rect rect;
            var at = cam != null && altar != null ? cam.WorldToScreenPoint(altar.transform.position + Vector3.up * 1.7f) : Vector3.zero;
            if (at.z > 0f) rect = new Rect(at.x / scale - size.x / 2f, (Screen.height - at.y) / scale - size.y, size.x, size.y);
            else rect = new Rect((width - size.x) / 2f, CanvasHeight * 0.62f, size.x, size.y);
            Fill(rect, new Color(0f, 0f, 0f, 0.65f));
            GUI.Label(rect, content, _prompt);
        }

        void DrawCards(float width)
        {
            var offer = Rewards.Mine.In(OpenRoom);
            if (offer == null) return;
            var me = Rewards.Me?.Invoke();
            var arm = me != null ? me.GetComponent<SwordArmController>() : null;
            var holds = arm != null ? arm.Wanted : Loadout.Sword;
            var wears = me != null ? Armour.WornBy(me) : default;
            var have = Rewards.Mine.Have;

            Fill(new Rect(0f, 0f, width, CanvasHeight), new Color(0f, 0f, 0f, Coop ? 0.45f : 0.6f));
            Shadowed(new Rect(0f, 80f, width, 48f), "НАГРАДА", _title);
            Shadowed(new Rect(0f, 126f, width, 26f), "Выберите одну. Остальные пропадут.", _hint);

            int n = offer.Cards.Count;
            float cw = 270f, ch = 262f, gap = 24f; // (room for a line of four rows and the rival it does not go with)
            float total = n * cw + (n - 1) * gap, x0 = Mathf.Round((width - total) / 2f), y = 175f;
            var e = Event.current;
            for (int i = 0; i < n; i++)
            {
                var card = offer.Cards[i];
                var r = new Rect(x0 + i * (cw + gap), y, cw, ch);
                bool over = r.Contains(e.mousePosition) && !have.AtLimit(card);
                Fill(r, over ? new Color(0.3f, 0.22f, 0.13f, 0.97f) : new Color(0.12f, 0.11f, 0.11f, 0.95f));
                Fill(new Rect(r.x, r.y, r.width, 5f), KindColor(card.Kind));
                Fill(new Rect(r.x + 12f, r.y + 16f, 34f, 34f), new Color(0.98f, 0.78f, 0.4f));
                GUI.Label(new Rect(r.x + 12f, r.y + 16f, 34f, 34f), (i + 1).ToString(), _number);
                GUI.Label(new Rect(r.x + 50f, r.y + 18f, r.width - 62f, 30f), KindWord(card.Kind), _kind);
                if (card.Kind == RewardKind.Upgrade && Upgrades.Of(card.Upgrade) is UpgradeSpec spec)
                {
                    // The path's tag: a small coloured label, so cards of one way of fighting are seen together.
                    var tag = new Rect(r.x + 50f, r.y + 44f, 150f, 17f);
                    Fill(tag, UpgradePaths.Colour(spec.Path));
                    GUI.Label(tag, UpgradePaths.Word(spec.Path) + StepWord(spec), _tag);
                }
                GUI.Label(new Rect(r.x + 10f, r.y + 60f, r.width - 20f, 64f), RewardText.Title(card), _name);
                GUI.Label(new Rect(r.x + 16f, r.y + 128f, r.width - 32f, ch - 136f), RewardText.Line(card, holds, wears, have), _line);
                if (e.type == EventType.MouseDown && e.button == 0 && over)
                {
                    e.Use();
                    Pick(i);
                    return;
                }
            }
            y += ch + 22f;
            Shadowed(new Rect(0f, y, width, 24f), "1 / 2 / 3 или щелчок — взять;  Esc или " + OpenKey + " — закрыть (можно вернуться к алтарю)", _hint);
            y += 26f;
            if (Coop) { Shadowed(new Rect(0f, y, width, 22f), "Совместная игра: мир не остановлен.", _hint); y += 24f; }
            var lines = Rewards.Mine.TakenLines();
            if (lines.Count > 0)
            {
                y += 10f;
                float w = Mathf.Min(760f, width - 40f), x = (width - w) / 2f;
                string text = "Уже взято: " + string.Join(";  ", lines);
                float h = _list.CalcHeight(new GUIContent(text), w);
                Fill(new Rect(x - 10f, y - 6f, w + 20f, h + 12f), new Color(0.09f, 0.085f, 0.09f, 0.85f));
                GUI.Label(new Rect(x, y, w, h), text, _list);
            }
            // The cards have the mouse and the keys: nothing under them gets them.
            if (e.type == EventType.MouseDown || e.type == EventType.MouseUp || e.type == EventType.KeyDown) e.Use();
        }

        static Color KindColor(RewardKind kind) =>
            kind == RewardKind.Heal ? new Color(0.45f, 0.85f, 0.45f) : kind == RewardKind.Gear ? new Color(0.55f, 0.7f, 0.95f) : new Color(0.98f, 0.78f, 0.4f);
    }
}
