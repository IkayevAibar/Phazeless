using Phazeless.AI;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// How much health a new floor gives back (<see cref="DifficultyRow.FloorHeal"/>). Every player
    /// is made anew on a new floor, and a new body has all its health: that is «Спокойно», and
    /// nothing here acts then. Otherwise, when the floor below begins, each player's health is what
    /// it was at the bottom of the stairs plus that share of what it had lost (in each pool, the
    /// lower one counting); one who lay without consciousness gets up with at least what a raise
    /// gives (<see cref="RunRules.RaiseHealthFraction"/>). Decided where the run is decided (offline,
    /// a co-op host); a client sees its body's health as the host has it. Not for a new run.
    /// </summary>
    public sealed class FloorHeal : MonoBehaviour
    {
        public DungeonRun Run;
        public RunRules Rules;

        /// <summary>The share of health each slot had at the end of the floor before; below 0: nothing to do.</summary>
        readonly float[] _had = new float[RunRecord.Slots];
        readonly bool[] _wasDown = new bool[RunRecord.Slots];
        float _share;
        float _waitFor;
        bool _hooked;
        int _floor = -1; // the floor of the run being played (the layout is gone by the time the next one begins)

        /// <summary>Bodies given their share so far (tests).</summary>
        public int Applied { get; private set; }

        public void Hook()
        {
            if (_hooked || Run == null) return;
            _hooked = true;
            Run.FloorStarting += OnFloorStarting;
            Run.FloorStarted += OnFloorStarted;
            if (Rules != null) Rules.Restarted += OnRestarted;
            Clear();
        }

        void OnDestroy()
        {
            if (!_hooked) return;
            if (Run != null)
            {
                Run.FloorStarting -= OnFloorStarting;
                Run.FloorStarted -= OnFloorStarted;
            }
            if (Rules != null) Rules.Restarted -= OnRestarted;
        }

        void Clear()
        {
            for (int i = 0; i < _had.Length; i++) _had[i] = -1f;
            _waitFor = 0f;
        }

        void OnRestarted(RunRules rules)
        {
            Clear();
            _floor = -1;
        }

        void OnFloorStarted(DungeonRun run) => _floor = run.Floor;

        void OnFloorStarting(DungeonRun run, int floor)
        {
            Clear();
            // Down the stairs only (not the first floor of a run, not the same floor again).
            int left = _floor;
            if (Rules == null || !Rules.Authority || left < 0 || floor != left + 1) return;
            // The floor being left: its row says what the stairs give.
            var row = CombatSettings.CurrentMode == CombatMode.Committed ? DifficultyTable.Row(run.Level, left) : DifficultyTable.Calm;
            if (row.FloorHeal >= 1f) return; // a new body has all its health: as before
            _share = Mathf.Clamp01(row.FloorHeal);
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (!IsPlayer(h)) continue;
                int slot = Slot(h);
                _wasDown[slot] = h.IsDead;
                _had[slot] = h.IsDead ? 0f : Mathf.Clamp01(h.Current / Mathf.Max(1f, h.MaxHealth));
            }
            _waitFor = 3f; // the new bodies come within a frame or two (a client's a little later)
        }

        void LateUpdate()
        {
            if (_waitFor <= 0f) return;
            _waitFor -= Time.unscaledDeltaTime;
            bool any = false;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (!IsPlayer(h)) continue;
                int slot = Slot(h);
                if (_had[slot] < 0f) continue;
                // A new body, at full health and on its feet: its share.
                if (h.IsDead || h.Current < h.MaxHealth) continue;
                float share = _had[slot] + _share * (1f - _had[slot]);
                if (_wasDown[slot]) share = Mathf.Max(share, Rules.RaiseHealthFraction);
                if (share < 1f) h.Revive(share);
                DungeonRun.Log(System.FormattableString.Invariant($"floor heal slot={slot} had={_had[slot]:F2} now={share:F2}"));
                _had[slot] = -1f;
                Applied++;
            }
            for (int s = 0; s < _had.Length; s++) any |= _had[s] >= 0f;
            if (!any) _waitFor = 0f;
        }

        bool IsPlayer(Health h) =>
            h != null && h.isActiveAndEnabled && !h.IsReplica && h.Faction == Faction.Players && h.gameObject.scene == gameObject.scene;

        int Slot(Health h) => Mathf.Clamp(Rules.SlotOf != null ? Rules.SlotOf(h) : 0, 0, RunRecord.Slots - 1);
    }
}
