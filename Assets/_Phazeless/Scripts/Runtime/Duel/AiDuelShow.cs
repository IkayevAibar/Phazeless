using System.Globalization;
using Phazeless.CameraRig;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Phazeless.Duel
{
    /// <summary>
    /// <see cref="AiDuel"/>s to look at: light, a camera on the middle of the fight (Q/E and the
    /// wheel work), the health bars, a line of text with the score, and one duel after another,
    /// each with the next seed. Put it on an empty GameObject in an empty scene and press Play,
    /// or start the built game with
    ///
    ///   -phazelessDuel left,right        skeleton or autopilot on either side, each with what it
    ///                                    holds after a colon if not the sword:
    ///                                    skeleton:mace+shield,autopilot:sword+shield
    ///   -phazelessDuelSeed N             seed of the first duel (default 1)
    ///   -phazelessDuelRounds N           quit a few seconds after the N-th (default: go on for ever)
    ///   -phazelessDuelTimeLimit seconds  a draw after this long (default 120)
    ///
    /// -phazelessCombat, -phazelessScreenshotEvery and -phazelessQuitAfter work as elsewhere; the
    /// screenshots stop a moment after the last fight is over. Every duel ends with one
    /// "[PhazelessDuel] ..." line in the log.
    /// </summary>
    public sealed class AiDuelShow : MonoBehaviour
    {
        public DuelFighter LeftFighter = DuelFighter.Skeleton;
        public DuelFighter RightFighter = DuelFighter.Skeleton;
        [Tooltip("The FreeAim combat mode has the sword only.")]
        public Loadout LeftLoadout = Loadout.Sword;
        public Loadout RightLoadout = Loadout.Sword;
        public Outfit LeftOutfit, RightOutfit;
        public int Seed = 1;
        [Tooltip("0: one duel after another without end. Otherwise the built game quits after this many.")]
        public int Rounds = 0;
        public float TimeLimit = AiDuel.DefaultTimeLimit;
        [Tooltip("Seconds the result stays before the next duel.")]
        public float Pause = 4f;

        public string ScreenshotDir;
        public float ScreenshotEvery;
        public float QuitAfter = -1f;

        public AiDuel Duel { get; private set; }
        public int LeftWins { get; private set; }
        public int RightWins { get; private set; }
        public int Draws { get; private set; }

        const float ShotsAfterTheEnd = 2f;
        int _round, _shots;
        float _overFor, _nextShot;
        Transform _middle;
        FollowCamera _camera;
        GUIStyle _style, _shadow;

        static void Log(string message) => Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", "[PhazelessDuel] " + message);

        /// <summary>A new scene with a show in it, instead of the scene of <paramref name="from"/>, which goes.</summary>
        public static AiDuelShow OpenInstead(GameObject from)
        {
            from.SetActive(false); // nothing of it starts any more
            var old = from.scene;
            SceneManager.SetActiveScene(SceneManager.CreateScene("Duel"));
            var go = new GameObject("Duel Show");
            go.SetActive(false); // until whoever asked has filled it in
            SceneManager.UnloadSceneAsync(old);
            return go.AddComponent<AiDuelShow>();
        }

        void Start()
        {
            Time.fixedDeltaTime = 1f / 60f;
            Physics.defaultSolverIterations = 12;
            Physics.defaultSolverVelocityIterations = 4;
            Application.runInBackground = true;
            if (Application.isBatchMode)
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = 60;
            }

            bool dark = Phazeless.Looks.Look.DarkOn;
            if (dark) Phazeless.Looks.DarkAtmosphere.Scene();
            else
            {
                var sun = new GameObject("Sun").AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.intensity = 1.1f;
                sun.shadows = LightShadows.Soft;
                sun.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
            }

            var cam = new GameObject("Main Camera") { tag = "MainCamera" }.AddComponent<Camera>();
            cam.gameObject.AddComponent<AudioListener>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.08f, 0.08f, 0.09f);
            _camera = cam.gameObject.AddComponent<FollowCamera>();
            _camera.Pitch = 30f; // lower than the game's: to see the swings
            _camera.Distance = 5f;
            _middle = new GameObject("Middle of the fight").transform;
            _middle.position = new Vector3(0f, 1f, 0f);
            _camera.Target = _middle;
            if (dark)
            {
                Phazeless.Looks.DarkAtmosphere.Camera(cam);
                var lantern = cam.GetComponent<Phazeless.Looks.Lantern>();
                lantern.Height = 1.8f;
                lantern.Intensity = 1.4f;
            }

            new GameObject("Health HUD").AddComponent<HealthDebugHud>();
            Phazeless.Feedback.FeedbackHub.Make(_middle.gameObject.scene, _camera); // (the fighters' scene; this object may be in another, see OpenInstead)
            NextRound();
            _nextShot = Time.realtimeSinceStartup + 0.3f; // the very first frames are black
        }

        void NextRound()
        {
            if (Duel != null)
            {
                Duel.gameObject.SetActive(false); // out of the physics world now, not at the end of the frame
                Destroy(Duel.gameObject);
            }
            _overFor = 0f;
            Duel = AiDuel.Create(Vector3.zero, LeftFighter, RightFighter, Seed + _round, TimeLimit, LeftLoadout, RightLoadout, LeftOutfit, RightOutfit);
            _round++;
            Log($"begins: {LeftFighter} ({Duel.Left.Loadout.Name()}) vs {RightFighter} ({Duel.Right.Loadout.Name()}) seed={Duel.Seed} combat={CombatSettings.CurrentMode} skeletons={AI.SkeletonTuning.CurrentMind} skill={AI.SkeletonTuning.CurrentSkill.ToString("F2", CultureInfo.InvariantCulture)}");
        }

        void Update()
        {
            float t = Time.realtimeSinceStartup;
            if (Duel.IsOver)
            {
                if (_overFor <= 0f)
                {
                    if (Duel.Outcome == DuelOutcome.LeftWins) LeftWins++;
                    else if (Duel.Outcome == DuelOutcome.RightWins) RightWins++;
                    else Draws++;
                    Log(Duel.Summary());
                }
                _overFor += Time.deltaTime;
                if (_overFor >= Pause)
                {
                    if (Rounds <= 0 || _round < Rounds) NextRound();
                    else Quit();
                }
            }
            if (QuitAfter >= 0f && t >= QuitAfter) Quit();

            if (!string.IsNullOrEmpty(ScreenshotDir) && ScreenshotEvery > 0f && t >= _nextShot && (!Duel.IsOver || _overFor < ShotsAfterTheEnd))
            {
                _nextShot = t + ScreenshotEvery;
                System.IO.Directory.CreateDirectory(ScreenshotDir);
                _shots++;
                string path = System.IO.Path.Combine(ScreenshotDir, $"shot_{_shots:0000}.png");
                ScreenCapture.CaptureScreenshot(path);
                Log($"screenshot {path} t={Duel.Seconds.ToString("F2", CultureInfo.InvariantCulture)} left={Doing(Duel.Left)} right={Doing(Duel.Right)}");
            }
        }

        static string Doing(DuelSide s) =>
            s.Health.IsDead ? "dead" : s.Ragdoll.IsLimp ? "down"
            : s.Arm.IsSwinging ? $"{s.Arm.Swing.Kind}@{s.Arm.Swing.Progress.ToString("F2", CultureInfo.InvariantCulture)}"
            : s.Arm.Parrying != SwingKind.None ? "parry:" + s.Arm.Parrying
            : s.Arm.State.ToString();

        void LateUpdate()
        {
            // Before the camera's own LateUpdate or after it: a frame's lag does not show.
            _middle.position = (Duel.Left.Ragdoll.Pelvis.position + Duel.Right.Ragdoll.Pelvis.position) * 0.5f;
        }

        void Quit()
        {
            if (!enabled) return;
            enabled = false;
            Log($"over: left {LeftWins}, right {RightWins}, draws {Draws}");
            Application.Quit(0);
        }

        void OnGUI()
        {
            if (Duel == null || Event.current.type != EventType.Repaint) return;
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(12, Screen.height / 45) };
                _style.normal.textColor = new Color(0.9f, 0.87f, 0.8f);
                _shadow = new GUIStyle(_style);
                _shadow.normal.textColor = Color.black;
            }
            string text = $"{LeftFighter} ({Duel.Left.Loadout.Name()}) vs {RightFighter} ({Duel.Right.Loadout.Name()})   seed {Duel.Seed}   combat: {(CombatSettings.CurrentMode == CombatMode.Committed ? "committed" : "free aim")}   " +
                          $"{Duel.Seconds.ToString("F1", CultureInfo.InvariantCulture)} s   score {LeftWins} : {RightWins}{(Draws > 0 ? $", draws {Draws}" : "")}\n" +
                          (Duel.IsOver ? Duel.Outcome.ToString() : $"left: {Doing(Duel.Left)}     right: {Doing(Duel.Right)}");
            var rect = new Rect(12f, 8f, Screen.width - 24f, _style.fontSize * 3.5f);
            GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), text, _shadow);
            GUI.Label(rect, text, _style);
        }
    }
}
