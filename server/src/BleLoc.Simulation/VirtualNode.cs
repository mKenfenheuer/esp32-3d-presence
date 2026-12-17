// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Net.Sockets;
using BleLoc.Protocol;
using BleLoc.Protocol.V1;
using Google.Protobuf;

namespace BleLoc.Simulation;

/// <summary>
/// Software node that speaks the UDP protocol like the firmware: HELLO, CONFIG with ACK,
/// heartbeats, buffered MEASUREMENTS, REQUEST_HELLO, IDENTIFY and a simulated enrollment.
/// </summary>
public sealed class VirtualNode : IAsyncDisposable
{
    private readonly NodeId _id;
    private readonly byte[] _key;
    private readonly IPEndPoint _server;
    private readonly UdpClient _udp;
    private readonly object _lock = new();
    private readonly List<Measurement> _buffer = [];
    private readonly CancellationTokenSource _cts = new();
    private readonly DateTime _bootTime = DateTime.UtcNow;
    private readonly Dictionary<uint, (FrameType Type, byte[] Payload, int Attempt, DateTime Due)> _pending = [];
    private Task? _receiveLoop;
    private Task? _timerLoop;
    private uint _seq;
    private uint _lastServerSeq;
    private uint _session;
    private uint _bootCount;
    private DateTime _lastFlush = DateTime.UtcNow;
    private DateTime _lastHeartbeat = DateTime.MinValue;
    private volatile bool _heartbeatNow;
    private DateTime _lastHello = DateTime.UtcNow;
    private uint _advertsSeen;
    private uint _framesSent;

    public VirtualNode(string nodeId, byte[] key, IPEndPoint server, uint bootCount = 1)
    {
        _id = NodeId.Parse(nodeId);
        _key = key;
        _server = server;
        _bootCount = bootCount;
        _session = (uint)Random.Shared.NextInt64(1, uint.MaxValue);
        _udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
    }

    public string Id => _id.ToString();
    public string Name { get; set; } = "";
    public Config? Config { get; private set; }
    public uint ConfigHash { get; private set; }
    public bool Connected => Config is not null;
    public bool Paused { get; set; }
    public int IdentifyRequests { get; private set; }
    public int Reboots { get; private set; }
    /// <summary>IRK the node reports when the server starts an enrollment.</summary>
    public (byte[] Irk, string Name)? EnrollmentResult { get; set; }

    /// <summary>When set, a PAIR command fails with this reason (Enrolled.error), e.g. "connect 13".</summary>
    public string? PairError { get; set; }
    /// <summary>Firmware version the node reports; 0.4.0 and later can make trackers play a sound.</summary>
    public string Firmware { get; set; } = "0.1.0-sim";
    /// <summary>Result a TRACKER_SOUND reports, after "sound &lt;address&gt; ".</summary>
    public string SoundResult { get; set; } = "ok";
    private volatile string _actionStatus = "";
    public List<Command> Commands { get; } = [];

    public void Start()
    {
        _receiveLoop = Task.Run(ReceiveLoop);
        _timerLoop = Task.Run(TimerLoop);
        SendHello(0);
    }

    public void Enqueue(SimulatedAdvert advert, double now)
    {
        if (Paused) return;
        _advertsSeen++;
        var cfg = Config;
        if (cfg is null) return;
        if (advert.Rssi < cfg.MinRssi && cfg.MinRssi != 0) return;
        var irks = cfg.Irks.Select(k => (k.Id, k.Irk.ToByteArray())).ToList();
        var m = AdvertDecoder.Decode(advert.Address, advert.RandomAddress, advert.ManufacturerData, (int)advert.Rssi, advert.TxPower, irks, cfg.ReportUnresolvedRpa,
            advert.ServiceData);
        if (m is null) return;
        if (cfg.IgnorePrefixes.Any(p => m.DeviceId.StartsWith(p, StringComparison.Ordinal))) return;
        m.AgeMs = (uint)Math.Max(0, (now - advert.Time) * 1000);
        lock (_lock)
        {
            _buffer.Add(m);
            if (_buffer.Count >= 32) FlushLocked();
        }
    }

    private async Task TimerLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { await Task.Delay(10, _cts.Token); } catch (OperationCanceledException) { return; }
            var now = DateTime.UtcNow;
            lock (_lock)
            {
                var flushMs = Config?.FlushIntervalMs is > 0 ? Config.FlushIntervalMs : 50;
                if (_buffer.Count > 0 && (now - _lastFlush).TotalMilliseconds >= flushMs) FlushLocked();

                foreach (var (seq, p) in _pending.ToList())
                {
                    if (p.Due > now) continue;
                    _pending.Remove(seq);
                    if (p.Attempt >= 5) continue;
                    var next = Send(p.Type, p.Payload);
                    _pending[next] = (p.Type, p.Payload, p.Attempt + 1, now.AddMilliseconds(250 << p.Attempt));
                }
            }

            // Like the firmware: keep saying HELLO until the server answers, e.g. when it starts later.
            bool helloPending;
            lock (_lock) helloPending = _pending.Values.Any(p => p.Type == FrameType.Hello);
            if (Config is null && !Paused && !helloPending && (now - _lastHello).TotalSeconds >= 5) SendHello(0);

            var hbInterval = Config?.HeartbeatIntervalS is > 0 ? Config.HeartbeatIntervalS : 10;
            if (Config is not null && !Paused && ((now - _lastHeartbeat).TotalSeconds >= hbInterval || _heartbeatNow))
            {
                _lastHeartbeat = now;
                _heartbeatNow = false;
                var hb = new Heartbeat
                {
                    Firmware = Firmware,
                    ActionStatus = _actionStatus,
                    UptimeS = (uint)(now - _bootTime).TotalSeconds,
                    FreeHeap = 150_000,
                    WifiRssi = -55,
                    AdvertsSeen = _advertsSeen,
                    FramesSent = _framesSent,
                    ConfigHash = ConfigHash,
                };
                lock (_lock) Send(FrameType.Heartbeat, hb.ToByteArray());
            }
        }
    }

    private void FlushLocked()
    {
        _lastFlush = DateTime.UtcNow;
        if (_buffer.Count == 0 || Paused) { _buffer.Clear(); return; }
        // Split so that every frame stays below the size limit.
        var batch = new Measurements();
        foreach (var m in _buffer)
        {
            batch.Items.Add(m);
            if (batch.CalculateSize() > FrameCodec.MaxPayloadSize - 80 || batch.Items.Count >= 32)
            {
                Send(FrameType.Measurements, batch.ToByteArray());
                batch = new Measurements();
            }
        }
        if (batch.Items.Count > 0) Send(FrameType.Measurements, batch.ToByteArray());
        _buffer.Clear();
    }

    private uint Send(FrameType type, byte[] payload)
    {
        var seq = ++_seq;
        var ts = (uint)(DateTime.UtcNow - _bootTime).TotalMilliseconds;
        var frame = FrameCodec.Encode(new Frame(type, _id, seq, ts, payload), _key);
        _framesSent++;
        try { _udp.Send(frame, frame.Length, _server); } catch (SocketException) { }
        return seq;
    }

    private void SendReliable(FrameType type, byte[] payload)
    {
        lock (_lock)
        {
            var seq = Send(type, payload);
            _pending[seq] = (type, payload, 1, DateTime.UtcNow.AddMilliseconds(250));
        }
    }

    private void SendHello(uint challenge)
    {
        _lastHello = DateTime.UtcNow;
        var hello = new Hello
        {
            Board = "simulator",
            Chip = "virtual",
            Firmware = Firmware,
            ConfigHash = ConfigHash,
            BootCount = _bootCount,
            Session = _session,
            Challenge = challenge,
            MaxDevices = 200,
            Name = Name,
            Ip = ByteString.CopyFrom(127, 0, 0, 1),
        };
        SendReliable(FrameType.Hello, hello.ToByteArray());
    }

    /// <summary>Simulates a reboot: new boot count and session, config is kept like NVS.</summary>
    public void Reboot()
    {
        lock (_lock)
        {
            _bootCount++;
            _session = (uint)Random.Shared.NextInt64(1, uint.MaxValue);
            _seq = 0;
            _lastServerSeq = 0;
            _pending.Clear();
            Reboots++;
        }
        SendHello(0);
    }

    private async Task ReceiveLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await _udp.ReceiveAsync(_cts.Token); }
            catch (OperationCanceledException) { return; }
            catch (SocketException) { continue; }
            catch (ObjectDisposedException) { return; }

            if (!FrameCodec.TryParse(r.Buffer, out var frame) || frame is null) continue;
            if (frame.Node != _id || !FrameCodec.Verify(r.Buffer, _key)) continue;
            // REQUEST_HELLO is accepted with any sequence number (docs/protocol.md).
            if (frame.Sequence <= _lastServerSeq && frame.Type != FrameType.Command) continue;

            try { Handle(frame); }
            catch (InvalidProtocolBufferException) { }
        }
    }

    private void Handle(Frame frame)
    {
        switch (frame.Type)
        {
            case FrameType.Config:
            {
                var cfg = Protocol.V1.Config.Parser.ParseFrom(frame.Payload);
                if (cfg.Session != _session) return;
                _lastServerSeq = frame.Sequence;
                Config = cfg;
                ConfigHash = FrameCodec.ConfigHash(frame.Payload);
                lock (_lock) foreach (var k in _pending.Where(p => p.Value.Type == FrameType.Hello).Select(p => p.Key).ToList()) _pending.Remove(k);
                SendAck(frame.Sequence, Ack.Types.Result.Ok);
                break;
            }
            case FrameType.Command:
            {
                var cmd = Command.Parser.ParseFrom(frame.Payload);
                if (cmd.Action == Command.Types.Action.RequestHello)
                {
                    SendHello(cmd.Challenge);
                    return;
                }
                if (cmd.Session != _session || frame.Sequence <= _lastServerSeq) return;
                _lastServerSeq = frame.Sequence;
                Commands.Add(cmd);
                switch (cmd.Action)
                {
                    case Command.Types.Action.Identify:
                        IdentifyRequests++;
                        SendAck(frame.Sequence, Ack.Types.Result.Ok);
                        break;
                    case Command.Types.Action.Reboot:
                        SendAck(frame.Sequence, Ack.Types.Result.Ok);
                        _ = Task.Delay(200).ContinueWith(_ => Reboot());
                        break;
                    case Command.Types.Action.EnrollStart:
                        SendAck(frame.Sequence, Ack.Types.Result.Ok);
                        if (EnrollmentResult is { } er)
                        {
                            _ = Task.Delay(1000).ContinueWith(_ =>
                            {
                                var e = new Enrolled { Irk = ByteString.CopyFrom(er.Irk), Name = er.Name, Address = ByteString.CopyFrom(new byte[6]) };
                                SendReliable(FrameType.Enrolled, e.ToByteArray());
                            });
                        }
                        break;
                    case Command.Types.Action.EnrollStop:
                        SendAck(frame.Sequence, Ack.Types.Result.Ok);
                        break;
                    case Command.Types.Action.TrackerSound:
                        // Like the firmware: connect without pairing, write the sound command, report the result.
                        if (cmd.PairAddress.Length != 6)
                        {
                            SendAck(frame.Sequence, Ack.Types.Result.Invalid);
                            break;
                        }
                        SendAck(frame.Sequence, Ack.Types.Result.Ok);
                        var target = Hex.Lower(cmd.PairAddress.Span);
                        _ = Task.Delay(300).ContinueWith(_ =>
                        {
                            _actionStatus = $"sound {target} {SoundResult}";
                            _heartbeatNow = true;
                        });
                        break;
                    case Command.Types.Action.Pair:
                        // Like the firmware: connect to the address, pair, report the IRK (empty for a fixed address).
                        if (cmd.PairAddress.Length != 6)
                        {
                            SendAck(frame.Sequence, Ack.Types.Result.Invalid);
                            break;
                        }
                        SendAck(frame.Sequence, Ack.Types.Result.Ok);
                        if (PairError is { } pairError)
                        {
                            _ = Task.Delay(300).ContinueWith(_ => SendReliable(FrameType.Enrolled, new Enrolled { Error = pairError }.ToByteArray()));
                        }
                        else if (EnrollmentResult is { } pr)
                        {
                            var addr = cmd.PairAddress;
                            _ = Task.Delay(500).ContinueWith(_ =>
                            {
                                var e = new Enrolled { Irk = ByteString.CopyFrom(pr.Irk), Name = pr.Name, Address = addr };
                                SendReliable(FrameType.Enrolled, e.ToByteArray());
                            });
                        }
                        break;
                    default:
                        SendAck(frame.Sequence, Ack.Types.Result.Unsupported);
                        break;
                }
                break;
            }
            case FrameType.Ack:
            {
                var ack = Ack.Parser.ParseFrom(frame.Payload);
                if (ack.Session != _session) return;
                _lastServerSeq = frame.Sequence;
                lock (_lock)
                {
                    // The server acknowledges the newest copy; drop every pending frame of that type up to it.
                    if (_pending.TryGetValue(ack.AckedSeq, out var p))
                        foreach (var k in _pending.Where(x => x.Value.Type == p.Type && x.Key <= ack.AckedSeq).Select(x => x.Key).ToList()) _pending.Remove(k);
                }
                break;
            }
        }
    }

    private void SendAck(uint seq, Ack.Types.Result result)
    {
        var ack = new Ack { Session = _session, AckedSeq = seq, Result = result };
        lock (_lock) Send(FrameType.Ack, ack.ToByteArray());
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try
        {
            if (_receiveLoop is not null) await _receiveLoop;
            if (_timerLoop is not null) await _timerLoop;
        }
        catch (Exception) { }
        _udp.Dispose();
        _cts.Dispose();
    }
}
