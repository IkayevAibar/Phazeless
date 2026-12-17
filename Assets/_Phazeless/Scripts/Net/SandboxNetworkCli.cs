using System.Collections.Generic;
using System.Globalization;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Sandbox;
using UnityEngine;

namespace Phazeless.Net
{
    /// <summary>
    /// Runs the sandbox's co-op from the command line, for trying it without clicking and for
    /// the two-process smoke test (Tools/net-smoke-test.sh). Added by <see cref="SandboxNetwork"/>
    /// when one of these options is present:
    ///
    ///   -phazelessHost [port]            host at start (default port 7777)
    ///   -phazelessJoin address[:port]    join a host at start
    ///   -phazelessBot dx,dz,seconds[,swing][,run]
    ///                                    this peer's player walks in world direction (dx, dz)
    ///                                    for that many seconds, one second after it appears,
    ///                                    instead of following the keyboard and mouse
    ///   -phazelessBot hunt,x,z[,run]     or: it walks up to world point (x, z) and cuts at it
    ///                                    with its sword until the process ends (the training
    ///                                    dummy stands at 0, 3.5)
    ///                                    Without -phazelessHost / -phazelessJoin the script
    ///                                    drives the offline player.
    ///   -phazelessSkeletons count        this many skeletons in the arena (0 to 8) instead of
    ///                                    the number the scene asks for (the Sandbox scene: 1).
    ///                                    Offline they are there at once; in a session it is the
    ///                                    host's number that counts, a client's does not matter.
    ///                                    The first one stands at (4, 8) and goes for any player
    ///                                    that comes within 6 m. 0 gives the arena without enemies
    ///                                    that the smoke test's older rounds were written for
    ///   -phazelessQuitAfter seconds      leave the session and quit after this long
    ///   -phazelessScreenshot path [seconds]
    ///                                    write a PNG of the screen to path this many seconds
    ///                                    after start (default 3), online or offline; logs
    ///                                    "screenshot path=...". Needs a window: with -batchmode
    ///                                    -nographics nothing is rendered, so it logs a failure
    ///   -phazelessTrace                  log the state once a second and positions at fixed
    ///                                    host times (see below)
    ///   -phazelessTestEvents             host: 3, 5 and 11 seconds after the first client joined,
    ///                                    shove crate 0, kill the dummy (it gets up 3 s later)
    ///                                    and hit the dummy for 25
    ///
    /// Everything it reports is one line starting with "[PhazelessNet]" and made of key=value
    /// facts.
    /// Always: "damaged", "died" and "revived" for every character as this peer sees it, and on
    /// the host "sword net=attacker hit=victim part=bone dmg=damage" for every blow of a blade.
    /// Offline the same facts start with "offline" and name the character instead of a net id:
    /// "offline damaged who=Player part=bone dmg=damage hp=left", "offline died who=...",
    /// "offline revived who=...", "offline sword who=Skeleton hit=Player part=bone dmg=damage".
    /// With -phazelessTrace:
    ///   tick   once a second: role, state and, per character, where it is and its health;
    ///          a client adds how far behind the host's clock it shows the world and how many
    ///          frames had no fresh snapshot. A skeleton's line on the host (and offline) adds
    ///          what its brain is doing: phase, target, attacks begun.
    ///   trace  where a body was at certain host times, about twice a second: the host logs
    ///          what it simulated, a client what its snapshots give for that time. The same ht
    ///          and net on two peers must give nearly the same pos.
    /// </summary>
    [DefaultExecutionOrder(50)] // after NetSession (-50) and the characters have moved for the frame
    public sealed class SandboxNetworkCli : MonoBehaviour
    {
        const string HostOption = "-phazelessHost";
        const string JoinOption = "-phazelessJoin";
        const string BotOption = "-phazelessBot";
        const string QuitOption = "-phazelessQuitAfter";
        const string TraceOption = "-phazelessTrace";
        const string EventsOption = "-phazelessTestEvents";
        const string ScreenshotOption = "-phazelessScreenshot";
        const string SkeletonsOption = "-phazelessSkeletons";
        const float DefaultScreenshotSeconds = 3f;

        // About half a second. Odd, so that every other trace time falls between two snapshots and
        // a client has to interpolate to answer.
        const int TraceEveryFixedSteps = 31;

        SandboxNetwork _network;
        NetSession _hooked;
        bool _trace, _events;
        float _quitAt = -1f;
        bool _quitting;
        float _quitDeadline;
        string _screenshotPath;
        float _screenshotAt = -1f;
        float _nextTick;
        string _role = "offline";

        // Host: test events.
        float _eventsStart = -1f;
        int _eventsDone;

        // Client: the next host time to report positions for.
        long _nextTraceStep = long.MinValue;
        readonly Dictionary<NetCharacter, System.Action<HitInfo, float>> _damageHandlers = new Dictionary<NetCharacter, System.Action<HitInfo, float>>();

        // Offline: the script drives the arena's own player; and what happens to the offline characters is logged.
        bool _offlineBot;
        readonly HashSet<Health> _offlineHooked = new HashSet<Health>();

        public static bool HasOptions(string[] args)
        {
            foreach (var a in args)
                if (a == HostOption || a == JoinOption || a == BotOption || a == QuitOption || a == TraceOption || a == EventsOption || a == ScreenshotOption || a == SkeletonsOption)
                    return true;
            return false;
        }

        // "-name" is an option, "-1,0,3" is a value.
        static bool IsOption(string arg) => arg.Length > 1 && arg[0] == '-' && char.IsLetter(arg[1]);

        static string F(float v) => v.ToString("F3", CultureInfo.InvariantCulture);
        // One line each, also in a windowed development player (which appends stack traces otherwise).
        static void Log(string message) => Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", "[PhazelessNet] " + message);

        void Start()
        {
            _network = GetComponent<SandboxNetwork>();
            var args = System.Environment.GetCommandLineArgs();

            if (Application.isBatchMode)
            {
                // Nothing paces a player without a window; the simulation wants about 60 frames a second.
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = 60;
                // One line per fact: a development build appends a stack trace to every log line otherwise.
                Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            }
            // Run from a script, a windowed player is usually not the focused window; it must not
            // pause then (the project setting is off), or timers like the screenshot never fire.
            Application.runInBackground = true;

            string host = null, join = null;
            bool wantHost = false;
            for (int i = 0; i < args.Length; i++)
            {
                string next = i + 1 < args.Length && !IsOption(args[i + 1]) ? args[i + 1] : null;
                switch (args[i])
                {
                    case HostOption: wantHost = true; host = next; break;
                    case JoinOption: join = next ?? "127.0.0.1"; break;
                    case TraceOption: _trace = true; break;
                    case EventsOption: _events = true; break;
                    case BotOption:
                        if (next != null && BotScript.TryParse(next, out var script)) _network.Bot = script;
                        else Log($"failed: {BotOption} wants dx,dz,seconds[,swing][,run] or hunt,x,z[,run], got '{next}'");
                        break;
                    case SkeletonsOption:
                        if (next != null && int.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out int skeletons) &&
                            skeletons >= 0 && skeletons <= SandboxBootstrap.MaxSkeletons && _network.Bootstrap != null)
                        {
                            // Before Host() below: the host spawns as many as its arena has.
                            _network.Bootstrap.SetSkeletonCount(skeletons);
                            Log($"skeletons count={skeletons}");
                        }
                        else Log($"failed: {SkeletonsOption} wants a number from 0 to {SandboxBootstrap.MaxSkeletons}, got '{next}'");
                        break;
                    case QuitOption:
                        if (next != null && float.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds))
                            _quitAt = Time.realtimeSinceStartup + Mathf.Max(0f, seconds);
                        else Log($"failed: {QuitOption} wants a number of seconds, got '{next}'");
                        break;
                    case ScreenshotOption:
                        if (next == null)
                        {
                            Log($"failed: {ScreenshotOption} wants path [seconds], got nothing");
                            break;
                        }
                        float delay = DefaultScreenshotSeconds;
                        string after = i + 2 < args.Length && !IsOption(args[i + 2]) ? args[i + 2] : null;
                        if (after != null && !float.TryParse(after, NumberStyles.Float, CultureInfo.InvariantCulture, out delay))
                        {
                            Log($"failed: {ScreenshotOption} wants path [seconds], got '{next} {after}'");
                            break;
                        }
                        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                        {
                            Log($"failed: {ScreenshotOption} needs a window, and this player renders nothing (-nographics)");
                            break;
                        }
                        _screenshotPath = System.IO.Path.GetFullPath(next);
                        _screenshotAt = Time.realtimeSinceStartup + Mathf.Max(0f, delay); // counted from here, like -phazelessQuitAfter
                        break;
                }
            }

            if (wantHost)
            {
                ushort port = NetProtocol.DefaultPort;
                if (host != null && !ushort.TryParse(host, out port))
                {
                    Log($"failed: {HostOption} wants a port number, got '{host}'");
                }
                else
                {
                    _role = "host";
                    if (!_network.Host(port)) Log("failed: " + _network.LastError);
                }
            }
            else if (join != null)
            {
                string address = join;
                ushort port = NetProtocol.DefaultPort;
                int colon = join.LastIndexOf(':');
                bool ok = true;
                if (colon > 0 && join.IndexOf(':') == colon) // one colon: address:port (more: a bare IPv6 address)
                {
                    address = join.Substring(0, colon);
                    ok = ushort.TryParse(join.Substring(colon + 1), out port);
                }
                if (!ok)
                {
                    Log($"failed: {JoinOption} wants address[:port], got '{join}'");
                }
                else
                {
                    _role = "client";
                    if (!_network.Join(address, port)) Log("failed: " + _network.LastError);
                }
            }
            else if (_network.Bot.HasValue)
            {
                _offlineBot = true;
            }
        }

        /// <summary>
        /// Offline: the script instead of the keyboard and mouse for the arena's own player, and
        /// a log line for whatever happens to the offline characters.
        /// </summary>
        void WatchOfflineCharacters()
        {
            var bootstrap = _network.Bootstrap;
            if (bootstrap == null) return;
            var player = bootstrap.Player;
            if (player != null && player.activeInHierarchy)
            {
                if (_offlineBot && player.GetComponent<ScriptedIntentBot>() == null)
                {
                    // The devices are still read, but only the script moves the body: one intent per frame.
                    var controller = player.GetComponent<PlayerController>();
                    if (controller != null) controller.ApplyLocally = false;
                    var bot = player.AddComponent<ScriptedIntentBot>();
                    bot.Script = _network.Bot.Value;
                    bot.ApplyLocally = true;
                    Log("offline bot who=" + player.name);
                }
                HookOffline(player);
            }
            if (bootstrap.Dummy != null) HookOffline(bootstrap.Dummy);
            foreach (var skeleton in bootstrap.Skeletons) HookOffline(skeleton);
        }

        void HookOffline(GameObject character)
        {
            var health = character != null ? character.GetComponent<Health>() : null;
            if (health == null || !_offlineHooked.Add(health)) return;
            _offlineHooked.RemoveWhere(h => h == null); // the ones that went with an earlier session
            string who = character.name;
            health.Damaged += (hit, damage) => Log($"offline damaged who={who} part={hit.Part} dmg={F(damage)} hp={F(health.Current)}");
            health.Died += () => Log($"offline died who={who}");
            health.Revived += () => Log($"offline revived who={who}");
            var arm = character.GetComponent<SwordArmController>();
            if (arm != null && arm.EnsureInitialized())
            {
                void Watch() => arm.Sword.Hit += (hit, target, damage) =>
                    Log($"offline sword who={who} hit={(target != null ? target.name : "?")} part={hit.Part} dmg={F(damage)}");
                Watch();
                arm.Rearmed += Watch; // another weapon in hand
            }
        }

        void Update()
        {
            var session = _network.Session;
            if (session != _hooked) Hook(session);
            if (session == null) WatchOfflineCharacters();

            if (_events && session != null && session.IsHost) RunTestEvents(session);
            if (_trace)
            {
                if (session != null && session.IsClientOnline) TraceClient(session);
                if (Time.unscaledTime >= _nextTick)
                {
                    _nextTick = Time.unscaledTime + 1f;
                    Tick(session);
                }
            }

            if (_screenshotPath != null && Time.realtimeSinceStartup >= _screenshotAt)
            {
                // Written at the end of this frame, once it has been rendered.
                string dir = System.IO.Path.GetDirectoryName(_screenshotPath);
                if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
                ScreenCapture.CaptureScreenshot(_screenshotPath);
                Log($"screenshot path={_screenshotPath} t={F(Time.realtimeSinceStartup)} role={_role} state={(session != null ? session.State.ToString() : "Offline")}");
                _screenshotPath = null;
            }

            if (_quitAt >= 0f && !_quitting && Time.realtimeSinceStartup >= _quitAt)
            {
                _quitting = true;
                _quitDeadline = Time.realtimeSinceStartup + 2f;
                Log("quitting");
                _network.ReadCommandLine = false;
                _network.Disconnect(); // say goodbye first: the others then know at once
            }
            if (_quitting && (_network.Session == null || Time.realtimeSinceStartup >= _quitDeadline))
            {
                enabled = false;
                Application.Quit(0);
            }
        }

        void FixedUpdate()
        {
            if (!_trace) return;
            var session = _network.Session;
            if (session == null || !session.IsHost) return;
            // The bodies are in the state of Time.fixedTime here, the same state the session's
            // snapshot of this step carries.
            long step = (long)System.Math.Round(Time.fixedTimeAsDouble / Time.fixedDeltaTime);
            if (step % TraceEveryFixedSteps != 0) return;
            string ht = (step * (double)Time.fixedDeltaTime).ToString("F3", CultureInfo.InvariantCulture);
            foreach (var c in session.Characters)
                if (c != null && c.Ragdoll != null)
                    Log($"trace ht={ht} net={c.NetworkObjectId} pos={NetSession.Format(c.Ragdoll.Pelvis.position)}");
            var crates = session.World.LooseBodies;
            if (crates.Count > 0 && crates[0] != null)
                Log($"trace ht={ht} crate=0 pos={NetSession.Format(crates[0].position)}");
        }

        /// <summary>Client: what this peer has for the host times the host traces.</summary>
        void TraceClient(NetSession session)
        {
            if (double.IsNegativeInfinity(session.RenderTime)) return;
            double interval = TraceEveryFixedSteps * (double)Time.fixedDeltaTime;
            long current = (long)System.Math.Floor(session.RenderTime / interval);
            if (_nextTraceStep == long.MinValue) _nextTraceStep = current + 1;
            if (current < _nextTraceStep) return;
            _nextTraceStep = current + 1;
            double hostTime = current * TraceEveryFixedSteps * (double)Time.fixedDeltaTime; // the same arithmetic as the host's
            string ht = hostTime.ToString("F3", CultureInfo.InvariantCulture);
            foreach (var c in session.Characters)
                if (c != null && c.TrySamplePelvis(hostTime, out var position))
                    Log($"trace ht={ht} net={c.NetworkObjectId} pos={NetSession.Format(position)}");
            if (session.TrySampleLooseBody(0, hostTime, out var crate))
                Log($"trace ht={ht} crate=0 pos={NetSession.Format(crate)}");
        }

        void Tick(NetSession session)
        {
            string state = session != null ? session.State.ToString() : "Offline";
            int players = session != null ? session.PlayerCount : 0;
            int chars = session != null ? session.Characters.Count : 0;
            Log($"tick t={F(Time.realtimeSinceStartup)} role={_role} state={state} players={players} chars={chars}");

            if (session == null || session.State == NetSessionState.Connecting)
            {
                // Offline: the arena's own player, to show that it stands.
                var player = _network.Bootstrap != null ? _network.Bootstrap.Player : null;
                var ragdoll = player != null ? player.GetComponent<ActiveRagdoll>() : null;
                if (ragdoll != null)
                    Log($"offlinePlayer pos={NetSession.Format(ragdoll.Pelvis.position)} grounded={(ragdoll.IsGrounded ? 1 : 0)} limp={(ragdoll.IsLimp ? 1 : 0)}");
                if (_network.Bootstrap != null)
                {
                    foreach (var skeleton in _network.Bootstrap.Skeletons)
                    {
                        var body = skeleton != null ? skeleton.GetComponent<ActiveRagdoll>() : null;
                        if (body == null) continue;
                        var hp = skeleton.GetComponent<Health>();
                        Log($"offlineSkeleton who={skeleton.name} pos={NetSession.Format(body.Pelvis.position)} hp={(hp != null ? F(hp.Current) : "?")}" +
                            $" dead={(hp != null && hp.IsDead ? 1 : 0)} limp={(body.IsLimp ? 1 : 0)}{BrainFacts(skeleton.GetComponent<SkeletonBrain>())}");
                    }
                }
                return;
            }

            foreach (var c in session.Characters)
            {
                if (c == null || c.Ragdoll == null) continue;
                var health = c.Health;
                Log($"char net={c.NetworkObjectId} kind={c.Info.Kind} owner={c.OwnerClientId} slot={c.Info.Slot} mine={(c.IsLocalCharacter ? 1 : 0)}" +
                    $" pos={NetSession.Format(c.Ragdoll.Pelvis.position)} hp={(health != null ? F(health.Current) : "?")}" +
                    $" dead={(health != null && health.IsDead ? 1 : 0)} limp={(c.Ragdoll.IsLimp ? 1 : 0)}" +
                    (session.IsHost
                        ? $" intents={c.IntentsReceived} intentLive={(c.IntentLive ? 1 : 0)}{BrainFacts(c.Brain)}"
                        : $" poses={c.PosesReceived} dropped={c.PosesDropped} starved={c.StarvedFrames} sent={c.IntentsSent}"));
            }
            if (session.IsHost)
            {
                Log($"net snapshots={session.SnapshotsSent} poseBytes={session.LastPoseBytes} worldBytes={session.LastWorldBytes} refusedIntents={session.IntentsRefused}");
            }
            else if (session.IsClientOnline)
            {
                var clock = session.Clock;
                Log($"playout behind={F((float)(clock.NewestHostTime - session.RenderTime))} offset={F((float)clock.Offset)} resyncs={clock.Resyncs}" +
                    $" poseMsgs={session.PoseMessagesReceived} worldMsgs={session.WorldMessagesReceived} malformed={session.MalformedMessages}");
            }
        }

        static string BrainFacts(SkeletonBrain brain)
        {
            if (brain == null) return "";
            var target = brain.Target;
            return $" phase={brain.Phase} target={(target != null ? target.transform.root.name.Replace(' ', '_') : "none")} attacks={brain.AttacksStarted}";
        }

        // ------------------------------------------------------------------ what happens to the characters

        void Hook(NetSession session)
        {
            if (_hooked != null)
            {
                _hooked.CharacterSpawned -= OnCharacterSpawned;
                _hooked.CharacterDespawned -= OnCharacterDespawned;
            }
            _damageHandlers.Clear();
            _hooked = session;
            _nextTraceStep = long.MinValue;
            if (session == null) return;
            session.CharacterSpawned += OnCharacterSpawned;
            session.CharacterDespawned += OnCharacterDespawned;
            foreach (var c in session.Characters) OnCharacterSpawned(c);
        }

        void OnCharacterSpawned(NetCharacter character)
        {
            if (character == null || character.Health == null || _damageHandlers.ContainsKey(character)) return;
            ulong id = character.NetworkObjectId;
            var health = character.Health;
            System.Action<HitInfo, float> onDamaged = (hit, damage) => Log($"damaged net={id} part={hit.Part} dmg={F(damage)}");
            _damageHandlers[character] = onDamaged;
            health.Damaged += onDamaged;
            health.Died += () => Log($"died net={id}");
            health.Revived += () => Log($"revived net={id}");
            if (!character.Armour.Worn.Nothing) Log($"wears net={id} worn={character.Armour.Worn.Name.Replace(' ', '-')}");
            // Host: whose blade it was (a client's copies of the blades do no damage and report nothing).
            var arm = character.SwordArm;
            if (arm != null)
            {
                void Watch() => arm.Sword.Hit += (hit, target, damage) =>
                {
                    var victim = target != null ? target.GetComponentInParent<NetCharacter>() : null;
                    Log($"sword net={id} hit={(victim != null ? victim.NetworkObjectId.ToString() : "?")} part={hit.Part} dmg={F(damage)}");
                };
                Watch();
                arm.Rearmed += Watch; // another weapon in hand
            }
        }

        void OnCharacterDespawned(NetCharacter character)
        {
            if (character != null) _damageHandlers.Remove(character);
        }

        // ------------------------------------------------------------------ host: scripted events for the smoke test

        void RunTestEvents(NetSession session)
        {
            if (_eventsStart < 0f)
            {
                if (session.PlayerCount < 2) return;
                _eventsStart = Time.time;
                Log("event start");
            }
            float t = Time.time - _eventsStart;
            if (_eventsDone == 0 && t >= 3f)
            {
                _eventsDone = 1;
                var crates = session.World.LooseBodies;
                if (crates.Count > 0 && crates[0] != null)
                {
                    crates[0].AddForce(new Vector3(4f, 4f, 3f), ForceMode.VelocityChange);
                    Log($"event pushCrate index=0 from={NetSession.Format(crates[0].position)}");
                }
            }
            var dummy = _network.Dummy;
            if (_eventsDone == 1 && t >= 5f)
            {
                _eventsDone = 2;
                if (dummy != null && dummy.Health != null)
                {
                    var hit = new HitInfo { Part = BodyPartId.Head, Point = dummy.Ragdoll.Part(BodyPartId.Head).Body.position, Damage = 1000f };
                    float dealt = dummy.Health.ApplyHit(in hit);
                    Log($"event killDummy net={dummy.NetworkObjectId} dealt={F(dealt)}");
                }
            }
            if (_eventsDone == 2 && t >= 11f)
            {
                _eventsDone = 3;
                if (dummy != null && dummy.Health != null)
                {
                    var hit = new HitInfo { Part = BodyPartId.Chest, Point = dummy.Ragdoll.Part(BodyPartId.Chest).Body.position, Damage = 25f };
                    float dealt = dummy.Health.ApplyHit(in hit);
                    Log($"event hitDummy net={dummy.NetworkObjectId} dealt={F(dealt)} hp={F(dummy.Health.Current)}");
                }
            }
        }
    }
}
