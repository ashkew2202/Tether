// Headset side of the monitor link. Listens for the monitor's UDP beacon, connects over TCP with the
// beacon's pairing code, forwards live data, and turns operator commands into C# calls on the main
// thread. Network trouble never touches recording: the CSVs on the headset are the record, this is
// only the live copy. Reconnects with back-off 1 -> 5 s; chain/event lines wait in the queue and are
// resent after a reconnect, samples are dropped oldest-first when the queue is full.
//
// Command line (testing): -tetherBeaconPort N, -tetherMonitor host:port (skip the beacon; pair from
// -tetherPair), -tetherDropLinkAt S -tetherDropLinkFor S (simulate a Wi-Fi drop S seconds in).
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Tether.Data;
using UnityEngine;

namespace Tether.Net
{
    public enum LinkState { Searching, Connecting, Connected, Rejected }

    [DefaultExecutionOrder(-100)]
    public class MonitorLink : MonoBehaviour
    {
        public const int DefaultBeaconPort = 47001;
        public const float StatusPeriodS = 1f;

        public SessionRecorder recorder;
        public int beaconPort = DefaultBeaconPort;

        /// <summary>
        /// Handles an operator command on the main thread. Return null if it was carried out, else a short
        /// reason the operator will see. Set by the session controller.
        /// </summary>
        public Func<WireCommand, string> CommandHandler;

        /// <summary>0..1 session progress for the status line. Set by the session controller.</summary>
        public Func<float> Progress;

        public event Action<WireCommand> StartSession;
        public event Action Pause, Resume, SkipTask, EndSession;
        public event Action<string> MarkTrialBad;

        public LinkState State => (LinkState)Volatile.Read(ref _state);
        public string PairCode => Volatile.Read(ref _pair) ?? "----";
        public string MonitorHost => Volatile.Read(ref _host);
        public string LastError => Volatile.Read(ref _lastError);
        public string DeviceId { get; private set; }
        public OutQueue Queue { get; } = new(2000);

        int _state;
        string _pair, _host, _lastError;
        int _port;
        volatile bool _stop;
        Thread _beaconThread, _linkThread;
        UdpClient _udp;
        TcpClient _tcp;
        readonly object _tcpLock = new();
        readonly AutoResetEvent _wake = new(false);
        readonly ConcurrentQueue<WireCommand> _inbox = new();
        string _model, _appVersion;
        float _nextStatus;
        double _dropAt = double.PositiveInfinity, _dropUntil;
        volatile bool _linkDown;
        AndroidJavaObject _multicastLock;

        TrackingSampler _tracking;
        HandSampler _hands;
        HeadGazeTracker _gaze;

        void Awake()
        {
            if (!recorder) recorder = FindFirstObjectByType<SessionRecorder>();
            _model = SystemInfo.deviceModel;
            _appVersion = Application.version;
            DeviceId = MakeDeviceId();
            ReadArgs();
        }

        void OnEnable()
        {
            if (!recorder) recorder = FindFirstObjectByType<SessionRecorder>();
            if (recorder)
            {
                recorder.ChainBlock += OnChain;
                recorder.EventLogged += OnEvent;
                recorder.LiveSampleTick += OnSampleTick;
                recorder.SessionClosed += OnClosed;
            }
            AcquireMulticastLock();
            _stop = false;
            if (_host == null)
            {
                _beaconThread = new Thread(BeaconLoop) { IsBackground = true, Name = "Tether beacon" };
                _beaconThread.Start();
            }
            _linkThread = new Thread(LinkLoop) { IsBackground = true, Name = "Tether link" };
            _linkThread.Start();
        }

        void OnDisable()
        {
            if (recorder)
            {
                recorder.ChainBlock -= OnChain;
                recorder.EventLogged -= OnEvent;
                recorder.LiveSampleTick -= OnSampleTick;
                recorder.SessionClosed -= OnClosed;
            }
            _stop = true;
            try { _udp?.Close(); } catch { /* closing */ }
            CloseTcp();
            _wake.Set();
            _linkThread?.Join(2000);
            _beaconThread?.Join(2000);
            try { _multicastLock?.Call("release"); } catch { /* not Android */ }
        }

        // ------------------------------------------------------------ recorder -> queue
        void OnChain(string file, int n, long bytes, string hash) { Queue.Enqueue(WireMessages.Chain(file, n, bytes, hash), false); _wake.Set(); }
        void OnEvent(EventRecord e) { Queue.Enqueue(WireMessages.Event(e), false); _wake.Set(); }
        void OnClosed(string manifest) { Queue.Enqueue(WireMessages.SessionClosed(recorder.SessionUid, manifest), false); _wake.Set(); }

        void OnSampleTick(SessionRecorder rec)
        {
            if (State != LinkState.Connected) return; // live view only: nothing to catch up on later
            if (!_tracking) _tracking = FindFirstObjectByType<TrackingSampler>();
            if (!_hands) _hands = FindFirstObjectByType<HandSampler>();
            if (!_gaze) _gaze = FindFirstObjectByType<HeadGazeTracker>();
            var head = _tracking ? _tracking.LastHead : default;
            Queue.Enqueue(WireMessages.Sample(SessionContext.TUnity, head,
                _tracking ? _tracking.LastLeft : default, _tracking ? _tracking.LastRight : default,
                _gaze ? _gaze.Last : default, _hands ? _hands.LastLeft : default, _hands ? _hands.LastRight : default), true);
            _wake.Set();
        }

        // ------------------------------------------------------------ main thread
        void Update()
        {
            while (_inbox.TryDequeue(out var cmd)) Handle(cmd);

            double now = Time.realtimeSinceStartupAsDouble;
            if (!_linkDown && now >= _dropAt)
            {
                _dropAt = double.PositiveInfinity;
                _linkDown = true;
                Debug.Log("[Tether] link: simulated Wi-Fi drop");
                CloseTcp();
            }
            if (_linkDown && now >= _dropUntil && double.IsPositiveInfinity(_dropAt))
            {
                _linkDown = false;
                Debug.Log("[Tether] link: simulated Wi-Fi back");
                _wake.Set();
            }

            if (Time.unscaledTime >= _nextStatus && State == LinkState.Connected)
            {
                _nextStatus = Time.unscaledTime + StatusPeriodS;
                bool rec = recorder && recorder.Recording;
                Queue.Enqueue(WireMessages.Status(SessionContext.Phase, SessionContext.ConditionId, SessionContext.TaskId,
                    SessionContext.InputMode, rec && recorder.LeftHandTracked, rec && recorder.RightHandTracked,
                    Progress?.Invoke() ?? 0f, recorder ? recorder.Fps : 0f, recorder ? recorder.TrackingLostPct : 0f,
                    rec ? recorder.SessionUid : ""), true);
                _wake.Set();
            }
        }

        void Handle(WireCommand cmd)
        {
            if (cmd.type == "error")
            {
                Volatile.Write(ref _lastError, cmd.message);
                Debug.LogWarning("[Tether] monitor: " + cmd.message);
                return;
            }
            if (!cmd.IsCommand) return;
            string problem;
            try { problem = CommandHandler != null ? CommandHandler(cmd) : "The headset app is not ready for commands."; }
            catch (Exception e) { Debug.LogException(e); problem = "The headset app hit an error: " + e.Message; }
            bool ok = problem == null;
            Queue.Enqueue(WireMessages.Ack(cmd.type, ok, ok ? "" : problem), false);
            _wake.Set();
            if (!ok) return;

            if (recorder && recorder.Recording)
            {
                switch (cmd.type)
                {
                    case "pause": recorder.LogEvent("app_paused", "", "operator"); break;
                    case "resume": recorder.LogEvent("app_resumed", "", "operator"); break;
                    case "mark_trial_bad":
                        recorder.LogEvent("trial_marked_bad", "", "operator", "none", Json.Write(Json.Obj(("reason", cmd.reason ?? ""))));
                        break;
                    default: recorder.LogEvent("operator_command", cmd.type, "operator"); break;
                }
            }
            switch (cmd.type)
            {
                case "start_session": StartSession?.Invoke(cmd); break;
                case "pause": Pause?.Invoke(); break;
                case "resume": Resume?.Invoke(); break;
                case "skip_task": SkipTask?.Invoke(); break;
                case "mark_trial_bad": MarkTrialBad?.Invoke(cmd.reason ?? ""); break;
                case "end_session": EndSession?.Invoke(); break;
            }
        }

        // ------------------------------------------------------------ beacon
        void BeaconLoop()
        {
            while (!_stop)
            {
                try
                {
                    using var udp = new UdpClient();
                    _udp = udp;
                    udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    udp.Client.Bind(new IPEndPoint(IPAddress.Any, beaconPort));
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    while (!_stop)
                    {
                        var data = udp.Receive(ref from);
                        var b = WireMessages.Parse(Encoding.UTF8.GetString(data).Trim());
                        if (b == null || b.type != "beacon" || b.port <= 0 || string.IsNullOrEmpty(b.pair)) continue;
                        // the beacon's own source address is what we can reach; its "host" field may be another NIC
                        string host = from.Address.ToString();
                        if (State != LinkState.Connected && State != LinkState.Connecting)
                        {
                            Volatile.Write(ref _host, host);
                            Volatile.Write(ref _port, b.port);
                            Volatile.Write(ref _pair, b.pair);
                            _wake.Set();
                        }
                    }
                }
                catch (Exception e) when (e is SocketException || e is ObjectDisposedException)
                {
                    if (_stop) return;
                    Volatile.Write(ref _lastError, "beacon: " + e.Message);
                    Thread.Sleep(1000);
                }
            }
        }

        // ------------------------------------------------------------ TCP
        void LinkLoop()
        {
            int backoff = 1;
            while (!_stop)
            {
                string host = Volatile.Read(ref _host);
                int port = Volatile.Read(ref _port);
                string pair = Volatile.Read(ref _pair);
                if (host == null || port <= 0 || pair == null || _linkDown)
                {
                    SetState(LinkState.Searching);
                    _wake.WaitOne(500);
                    continue;
                }
                SetState(LinkState.Connecting);
                bool helloSent = false;
                try
                {
                    var tcp = new TcpClient { NoDelay = true };
                    var ar = tcp.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(3000) || !tcp.Connected) { tcp.Close(); throw new IOException("connect timed out"); }
                    tcp.EndConnect(ar);
                    lock (_tcpLock) _tcp = tcp;
                    var stream = tcp.GetStream();
                    var hello = Encoding.UTF8.GetBytes(WireMessages.Hello(DeviceId, _model, _appVersion, pair));
                    stream.Write(hello, 0, hello.Length);
                    helloSent = true;
                    SetState(LinkState.Connected);
                    Volatile.Write(ref _lastError, null);
                    Debug.Log($"[Tether] link: connected to monitor {host}:{port} (pair {pair})");
                    backoff = 1;
                    var reader = new Thread(() => ReadLoop(tcp)) { IsBackground = true, Name = "Tether link reader" };
                    reader.Start();
                    WriteLoop(tcp, stream);
                }
                catch (Exception e) when (e is IOException || e is SocketException || e is ObjectDisposedException || e is InvalidOperationException)
                {
                    if (!_stop && !_linkDown) Volatile.Write(ref _lastError, e.Message);
                }
                CloseTcp();
                if (_stop) break;
                if (State != LinkState.Rejected) SetState(LinkState.Searching);
                if (helloSent) Debug.Log("[Tether] link: disconnected, retrying");
                _wake.WaitOne(backoff * 1000);
                backoff = Math.Min(5, backoff + 1);
                if (Volatile.Read(ref _host) != null && State == LinkState.Rejected) SetState(LinkState.Searching);
            }
        }

        void WriteLoop(TcpClient tcp, NetworkStream stream)
        {
            while (!_stop && tcp.Connected && !_linkDown)
            {
                while (Queue.TryDequeue(out var line))
                {
                    var bytes = Encoding.UTF8.GetBytes(line);
                    try { stream.Write(bytes, 0, bytes.Length); }
                    catch
                    {
                        if (!OutQueue.IsDroppable(line)) Queue.PushFront(line);
                        throw;
                    }
                }
                _wake.WaitOne(50);
                lock (_tcpLock) if (_tcp != tcp) return; // reader closed it
            }
        }

        void ReadLoop(TcpClient tcp)
        {
            try
            {
                using var sr = new StreamReader(tcp.GetStream(), new UTF8Encoding(false));
                string line;
                while (!_stop && (line = sr.ReadLine()) != null)
                {
                    var cmd = WireMessages.Parse(line);
                    if (cmd == null) continue;
                    if (cmd.type == "error") SetState(LinkState.Rejected);
                    _inbox.Enqueue(cmd);
                }
            }
            catch (Exception) { /* closed */ }
            lock (_tcpLock) if (_tcp == tcp) { try { tcp.Close(); } catch { } _tcp = null; }
            _wake.Set();
        }

        void CloseTcp()
        {
            lock (_tcpLock)
            {
                try { _tcp?.Close(); } catch { /* closing */ }
                _tcp = null;
            }
        }

        void SetState(LinkState s) => Volatile.Write(ref _state, (int)s);

        // ------------------------------------------------------------ setup helpers
        void ReadArgs()
        {
            var a = Environment.GetCommandLineArgs();
            string Arg(string n) { for (int i = 0; i < a.Length - 1; i++) if (a[i] == n) return a[i + 1]; return null; }
            double D(string s, double dflt) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : dflt;

            if (int.TryParse(Arg("-tetherBeaconPort"), out var bp)) beaconPort = bp;
            var mon = Arg("-tetherMonitor");
            if (!string.IsNullOrEmpty(mon) && mon.Contains(":"))
            {
                var parts = mon.Split(':');
                _host = parts[0];
                int.TryParse(parts[1], out _port);
                _pair = Arg("-tetherPair") ?? "0000";
            }
            var dropAt = Arg("-tetherDropLinkAt");
            if (dropAt != null)
            {
                _dropAt = D(dropAt, double.PositiveInfinity);
                _dropUntil = _dropAt + D(Arg("-tetherDropLinkFor"), 5);
            }
        }

        static string MakeDeviceId()
        {
            // monitor rule: [A-Za-z0-9_-]{1,16}; pseudonymous, stable per device
            using var sha = System.Security.Cryptography.SHA256.Create();
            var h = HashChain.ToHex(sha.ComputeHash(Encoding.UTF8.GetBytes(SystemInfo.deviceUniqueIdentifier ?? "")));
            string prefix = Application.platform == RuntimePlatform.Android ? "Q3" : Application.isEditor ? "ED" : "PC";
            return prefix + "-" + h.Substring(0, 8);
        }

        void AcquireMulticastLock()
        {
            // Android drops broadcast UDP (the beacon) unless a multicast lock is held.
            if (Application.platform != RuntimePlatform.Android) return;
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var wifi = activity.Call<AndroidJavaObject>("getSystemService", "wifi");
                _multicastLock = wifi.Call<AndroidJavaObject>("createMulticastLock", "tether-beacon");
                _multicastLock.Call("setReferenceCounted", false);
                _multicastLock.Call("acquire");
            }
            catch (Exception e) { Debug.LogWarning("[Tether] multicast lock: " + e.Message); }
        }
    }
}
