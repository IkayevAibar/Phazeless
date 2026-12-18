using System.Collections.Generic;
using System.Globalization;
using Phazeless.Combat;
using Phazeless.Dungeon;
using UnityEngine;

namespace Phazeless.Net
{
    /// <summary>
    /// The dungeon's co-op from the command line (the built game starts in the Dungeon scene);
    /// added by <see cref="DungeonNetwork"/> when one of these options is present:
    ///
    ///   -phazelessHost [port]            host the dungeon at start (default port 7777)
    ///   -phazelessJoin address[:port]    join a host's dungeon at start
    ///   -phazelessTrace                  log the state once a second and positions at fixed
    ///                                    host times, as the sandbox's -phazelessTrace does
    ///   -phazelessQuitAfter seconds      leave the session (saying goodbye) and quit
    ///
    /// With -phazelessSandbox these mean the sandbox's session instead (SandboxNetworkCli).
    /// -phazelessAutopilot (see DungeonCommandLine) makes this peer's own player play by itself
    /// in the session too. Other dungeon options (seed, rooms, screenshots) are DungeonCli's.
    ///
    /// Lines start with "[PhazelessNet]": "died net=id", "damaged net=id ...", "sword net=id
    /// hit=id ..." (host), "trace ht=... net=id pos=x,y,z" and "trace ht=... crate=0 pos=..."
    /// (with -phazelessTrace; a client's are what it shows for that host time), and "tick ..."
    /// once a second; for what is picked up "holds net=id loadout=mace" when it changes, and once a
    /// second "items ..." and "lies epoch=1 item=3 kind=mace pos=x,y,z" for each one at rest. The dungeon's own facts ("[PhazelessDungeon] door=1 open=True", "floor=2
    /// ...", "woke room=3", "cleared room=3") are logged by DungeonRun on every peer.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public sealed class DungeonNetworkCli : MonoBehaviour
    {
        const string HostOption = "-phazelessHost";
        const string JoinOption = "-phazelessJoin";
        const string QuitOption = "-phazelessQuitAfter";
        const string TraceOption = "-phazelessTrace";
        const int TraceEveryFixedSteps = 31; // as SandboxNetworkCli

        DungeonNetwork _network;
        NetSession _hooked;
        bool _trace;
        float _quitAt = -1f;
        bool _quitting;
        float _quitDeadline;
        float _nextTick;
        string _role = "offline";
        long _nextTraceStep = long.MinValue;
        readonly HashSet<NetCharacter> _hookedCharacters = new HashSet<NetCharacter>();

        public static bool HasOptions(string[] args)
        {
            foreach (var a in args)
                if (a == HostOption || a == JoinOption || a == TraceOption) return true;
            return false;
        }

        static bool IsOption(string arg) => arg.Length > 1 && arg[0] == '-' && char.IsLetter(arg[1]);
        static string F(float v) => v.ToString("F3", CultureInfo.InvariantCulture);
        static void Log(string message) => Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", "[PhazelessNet] " + message);

        void Start()
        {
            _network = GetComponent<DungeonNetwork>();
            var bootstrap = _network.Bootstrap;
            var args = System.Environment.GetCommandLineArgs();
            if (Application.isBatchMode)
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = 60;
                Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            }
            Application.runInBackground = true;
            if (bootstrap.CommandLine != null && bootstrap.CommandLine.Autopilot) _network.UseAutopilot = true;
            var cli = GetComponent<DungeonCli>();
            if (cli != null) cli.PlayerSource = () => _network.LocalPlayerBody != null ? _network.LocalPlayerBody : bootstrap.Player;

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
                    case QuitOption:
                        if (next != null && float.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds))
                        {
                            _quitAt = Mathf.Max(0f, seconds);
                            if (bootstrap.CommandLine != null) bootstrap.CommandLine.QuitHandledElsewhere = true;
                        }
                        break;
                }
            }

            if (wantHost)
            {
                ushort port = NetProtocol.DefaultPort;
                if (host != null && !ushort.TryParse(host, out port)) Log($"failed: {HostOption} wants a port number, got '{host}'");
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
                if (colon > 0 && join.IndexOf(':') == colon)
                {
                    address = join.Substring(0, colon);
                    ok = ushort.TryParse(join.Substring(colon + 1), out port);
                }
                if (!ok) Log($"failed: {JoinOption} wants address[:port], got '{join}'");
                else
                {
                    _role = "client";
                    if (!_network.Join(address, port)) Log("failed: " + _network.LastError);
                }
            }
        }

        void Update()
        {
            var session = _network.Session;
            if (session != _hooked)
            {
                _hooked = session;
                _hookedCharacters.Clear();
                _nextTraceStep = long.MinValue;
            }
            if (session != null) HookCharacters(session);
            if (_trace && session != null && session.IsClientOnline) TraceClient(session);
            if (Time.unscaledTime >= _nextTick)
            {
                _nextTick = Time.unscaledTime + 1f;
                Tick(session);
            }

            float t = Time.realtimeSinceStartup;
            if (_quitAt >= 0f && !_quitting && t >= _quitAt)
            {
                _quitting = true;
                _quitDeadline = t + 2f;
                Log("quitting");
                _network.Disconnect(); // say goodbye first
            }
            if (_quitting && (_network.Session == null || t >= _quitDeadline))
            {
                enabled = false;
                Application.Quit(0);
            }
        }

        void HookCharacters(NetSession session)
        {
            foreach (var c in session.Characters)
            {
                if (c == null || c.Health == null || !_hookedCharacters.Add(c)) continue;
                ulong id = c.NetworkObjectId;
                var kind = c.Info.Kind;
                c.Health.Damaged += (hit, damage) => Log($"damaged net={id} kind={kind} part={hit.Part} dmg={F(damage)} source={hit.Source}");
                c.Health.Died += () => Log($"died net={id} kind={kind}");
                c.Health.Revived += () => Log($"revived net={id} kind={kind}");
                var arm = c.SwordArm;
                if (arm != null)
                {
                    void Holds() => Log($"holds net={id} kind={kind}{(c.Info.Kind == NetCharacterKind.Skeleton ? " enemy=" + AI.Enemies.Of(c.Info.Enemy).Name : "")} mine={(c.IsLocalCharacter ? 1 : 0)} loadout={arm.Loadout.Name()}");
                    Holds();
                    arm.Rearmed += Holds;
                    void Wears() => Log($"wears net={id} kind={kind} mine={(c.IsLocalCharacter ? 1 : 0)} worn={c.Armour.Worn.Name.Replace(' ', '-')}");
                    if (!c.Armour.Worn.Nothing) Wears();
                    c.Armour.Changed += Wears;
                }
                if (arm != null && session.IsHost)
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
            _hookedCharacters.RemoveWhere(c => c == null);
        }

        void FixedUpdate()
        {
            if (!_trace) return;
            var session = _network.Session;
            if (session == null || !session.IsHost) return;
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

        void TraceClient(NetSession session)
        {
            if (double.IsNegativeInfinity(session.RenderTime) || !session.ShowWorld) return;
            double interval = TraceEveryFixedSteps * (double)Time.fixedDeltaTime;
            long current = (long)System.Math.Floor(session.RenderTime / interval);
            if (_nextTraceStep == long.MinValue) _nextTraceStep = current + 1;
            if (current < _nextTraceStep) return;
            _nextTraceStep = current + 1;
            double hostTime = current * TraceEveryFixedSteps * (double)Time.fixedDeltaTime;
            string ht = hostTime.ToString("F3", CultureInfo.InvariantCulture);
            foreach (var c in session.Characters)
                if (c != null && c.TrySamplePelvis(hostTime, out var position))
                    Log($"trace ht={ht} net={c.NetworkObjectId} pos={NetSession.Format(position)}");
            if (session.TrySampleLooseBody(0, hostTime, out var crate))
                Log($"trace ht={ht} crate=0 pos={NetSession.Format(crate)}");
        }

        void Tick(NetSession session)
        {
            var run = _network.Run;
            string state = session != null ? session.State.ToString() : "Offline";
            int players = session != null ? session.PlayerCount : 0;
            int chars = session != null ? session.Characters.Count : 0;
            string dungeon = run != null && run.Layout != null
                ? $" floor={run.Floor + 1} seed={run.Layout.Seed} signature={run.Layout.Signature:X8} epoch={_network.Epoch} {run.State}"
                : "";
            Log($"tick t={F(Time.realtimeSinceStartup)} role={_role} state={state} players={players} chars={chars}{dungeon}");
            if (session == null) return;
            if (run != null && run.Items != null)
            {
                var items = _network.Items;
                Log($"items epoch={_network.Epoch} count={run.Items.Items.Count} lists={items.ListsSent} motions={items.MotionsSent} bytes={items.LastListBytes}" +
                    $" asked={items.RequestsSent} requests={items.RequestsReceived} refused={items.RequestsRefused} malformed={items.Malformed}");
                foreach (var item in run.Items.Items)
                    if (item.AtRest && item.Shown) Log($"lies epoch={_network.Epoch} item={item.Id} kind={item.Kind.LogName()} pos={NetSession.Format(item.Center)}");
            }
            foreach (var c in session.Characters)
            {
                if (c == null || c.Ragdoll == null) continue;
                var health = c.Health;
                Log($"char net={c.NetworkObjectId} kind={c.Info.Kind} mine={(c.IsLocalCharacter ? 1 : 0)} pos={NetSession.Format(c.Ragdoll.Pelvis.position)}" +
                    $" hp={(health != null ? F(health.Current) : "?")} dead={(health != null && health.IsDead ? 1 : 0)}");
            }
        }
    }
}
