// SPDX-License-Identifier: Apache-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using BleLoc.Protocol;
using BleLoc.Protocol.V1;
using BleLoc.Server.Data;
using BleLoc.Server.Engine;
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Services;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BleLoc.Server.Transport;

/// <summary>
/// Receives and sends the signed UDP frames (docs/protocol.md): key lookup, HMAC check,
/// sessions with replay protection, acknowledgements with retries and node status.
/// </summary>
public sealed class UdpTransport(
    IOptions<BleLocOptions> options,
    IServiceScopeFactory scopes,
    NodeRuntime runtime,
    NodeConfigBuilder configBuilder,
    MeasurementQueue measurements,
    DbWorkQueue dbQueue,
    EngineClock clock,
    SiteModelProvider siteModel,
    EnrollmentService enrollment,
    ILogger<UdpTransport> log) : BackgroundService
{
    private const int TimestampWindowMs = 5000;
    private static readonly TimeSpan ChallengeLifetime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HelloRequestInterval = TimeSpan.FromSeconds(5);
    private static readonly int[] RetryDelaysMs = [250, 500, 1000, 2000, 4000];

    private readonly ConcurrentDictionary<string, byte[]> _keys = new();
    private readonly ConcurrentDictionary<(string Node, uint Seq), TaskCompletionSource<Ack>> _awaitingAck = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _configLocks = new();
    private Socket? _socket;

    public int BoundPort { get; private set; }
    public long RejectedFrames;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await ReloadKeysAsync(cancellationToken);
        siteModel.Changed += model => { _ = ReloadKeysAsync(CancellationToken.None); };

        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
        _socket.Bind(new IPEndPoint(IPAddress.Any, options.Value.UdpPort));
        BoundPort = ((IPEndPoint)_socket.LocalEndPoint!).Port;
        log.LogInformation("UDP transport listening on port {Port}", BoundPort);
        await base.StartAsync(cancellationToken);
    }

    public async Task ReloadKeysAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var nodes = await db.Nodes.AsNoTracking().Select(n => new { n.Id, n.Key, n.Enabled, n.LastBootCount, n.LastSequence, n.Firmware, n.Board, n.Chip, n.LastSeen }).ToListAsync(ct);
        foreach (var n in nodes)
        {
            if (n.Enabled && n.Key.Length == FrameCodec.KeySize) _keys[n.Id] = n.Key;
            else _keys.TryRemove(n.Id, out _);
            var status = runtime.Get(n.Id);
            if (status.BootCount == 0) status.BootCount = n.LastBootCount;
            if (status.LastSequence == 0) status.LastSequence = n.LastSequence;
            status.Firmware ??= n.Firmware;
            status.Board ??= n.Board;
            status.Chip ??= n.Chip;
            status.LastSeen ??= n.LastSeen;
            runtime.Pending.TryRemove(n.Id, out _);
        }
        foreach (var id in _keys.Keys.Except(nodes.Where(n => n.Enabled).Select(n => n.Id)).ToList()) _keys.TryRemove(id, out _);
        foreach (var id in runtime.Nodes.Keys.Except(nodes.Select(n => n.Id)).ToList()) runtime.Nodes.TryRemove(id, out _);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var watchdog = Task.Run(() => WatchdogAsync(stoppingToken), stoppingToken);
        var buffer = new byte[2048];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        while (!stoppingToken.IsCancellationRequested)
        {
            SocketReceiveMessageFromResult result;
            try
            {
                result = await _socket!.ReceiveMessageFromAsync(buffer, SocketFlags.None, any, stoppingToken);
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException ex)
            {
                log.LogDebug(ex, "UDP receive error");
                continue;
            }

            try
            {
                HandleDatagram(buffer.AsSpan(0, result.ReceivedBytes).ToArray(), (IPEndPoint)result.RemoteEndPoint, result.PacketInformation.Address);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Invalid datagram from {Endpoint}", result.RemoteEndPoint);
            }
        }
        await watchdog;
    }

    internal void HandleDatagram(byte[] data, IPEndPoint remote, IPAddress? local)
    {
        if (!FrameCodec.TryParse(data, out var frame) || frame is null)
        {
            Interlocked.Increment(ref RejectedFrames);
            return;
        }

        var nodeId = frame.Node.ToString();
        if (!_keys.TryGetValue(nodeId, out var key))
        {
            runtime.SeenPending(nodeId, remote);
            return;
        }

        var status = runtime.Get(nodeId);
        if (!FrameCodec.Verify(data, key))
        {
            status.FramesRejected++;
            Interlocked.Increment(ref RejectedFrames);
            return;
        }

        if (frame.Type == FrameType.Hello)
        {
            HandleHello(frame, status, remote, local);
            return;
        }

        if (!status.HasSession)
        {
            RequestHello(status, key, remote);
            return;
        }

        if (frame.Sequence <= status.LastSequence || !CheckTimestamp(status, frame.Timestamp))
        {
            status.FramesRejected++;
            return;
        }

        if (frame.Sequence > status.LastSequence + 1) status.FramesLost += frame.Sequence - status.LastSequence - 1;
        status.LastSequence = frame.Sequence;
        status.FramesReceived++;
        status.Endpoint = remote;
        if (local is not null && !local.Equals(IPAddress.Any)) status.LocalAddress = local;
        status.LastSeen = DateTime.UtcNow;
        if (!status.Online) SetOnline(status, true);

        switch (frame.Type)
        {
            case FrameType.Measurements:
                HandleMeasurements(frame, status);
                break;
            case FrameType.Heartbeat:
                HandleHeartbeat(frame, status);
                break;
            case FrameType.Enrolled:
                var enrolled = Enrolled.Parser.ParseFrom(frame.Payload);
                enrollment.OnEnrolled(status.Id, enrolled);
                SendAck(status, frame.Sequence, Ack.Types.Result.Ok);
                break;
            case FrameType.Ack:
                var ack = Ack.Parser.ParseFrom(frame.Payload);
                if (_awaitingAck.TryRemove((status.Id, ack.AckedSeq), out var tcs)) tcs.TrySetResult(ack);
                break;
            default:
                status.FramesRejected++;
                break;
        }
    }

    private bool CheckTimestamp(NodeStatus status, uint timestamp)
    {
        var lag = unchecked((int)(clock.Millis32 - (timestamp + status.ClockOffset)));
        if (lag < 0)
        {
            // The node clock runs slightly fast or the first frame was delayed: tighten the offset.
            if (lag < -TimestampWindowMs) return false;
            status.ClockOffset = unchecked((uint)(status.ClockOffset + lag));
            return true;
        }
        return lag <= TimestampWindowMs;
    }

    private void HandleHello(Frame frame, NodeStatus status, IPEndPoint remote, IPAddress? local)
    {
        var hello = Hello.Parser.ParseFrom(frame.Payload);
        var newBoot = hello.BootCount > status.BootCount;
        var answeredChallenge = status.Challenge is not null && hello.Challenge == status.Challenge
            && DateTime.UtcNow - status.ChallengeSent < ChallengeLifetime;
        var sameBoot = hello.BootCount == status.BootCount && status.HasSession && hello.Session == status.Session && frame.Sequence > status.LastSequence;

        if (!newBoot && !answeredChallenge && !sameBoot)
        {
            status.FramesRejected++;
            log.LogDebug("HELLO from {Node} rejected (boot {Boot}, known {Known})", status.Id, hello.BootCount, status.BootCount);
            return;
        }

        status.HasSession = true;
        status.Session = hello.Session;
        status.BootCount = hello.BootCount;
        status.LastSequence = frame.Sequence;
        status.ClockOffset = unchecked(clock.Millis32 - frame.Timestamp);
        status.Challenge = null;
        status.Endpoint = remote;
        if (local is not null && !local.Equals(IPAddress.Any)) status.LocalAddress = local;
        status.Firmware = hello.Firmware;
        status.Board = hello.Board;
        status.Chip = hello.Chip;
        status.ReportedConfigHash = hello.ConfigHash;
        status.LastSeen = DateTime.UtcNow;
        status.LastHeartbeat = DateTime.UtcNow;
        status.FramesReceived++;
        SetOnline(status, true);
        log.LogInformation("Node {Node} session opened (boot {Boot}, firmware {Firmware}, {Endpoint})", status.Id, hello.BootCount, hello.Firmware, remote);

        var (id, boot, seq, fw, board, chip) = (status.Id, hello.BootCount, frame.Sequence, hello.Firmware, hello.Board, hello.Chip);
        var name = hello.Name;
        dbQueue.Enqueue(async db =>
        {
            var node = await db.Nodes.FindAsync(id);
            if (node is null) return;
            node.LastBootCount = boot;
            node.LastSequence = seq;
            node.Firmware = fw;
            node.Board = board;
            node.Chip = chip;
            node.LastSeen = DateTime.UtcNow;
            if (string.IsNullOrEmpty(node.Name) && !string.IsNullOrEmpty(name)) node.Name = name;
            await db.SaveChangesAsync();
        });

        var helloSeq = frame.Sequence;
        _ = Task.Run(async () =>
        {
            var cfg = await configBuilder.BuildAsync(status.Id, status.Session);
            if (cfg is null) return;
            if (FrameCodec.ConfigHash(cfg.ToByteArray()) == hello.ConfigHash) SendAck(status, helloSeq, Ack.Types.Result.Ok);
            else await SendConfigAsync(status.Id);
        });
    }

    private void HandleMeasurements(Frame frame, NodeStatus status)
    {
        var batch = Measurements.Parser.ParseFrom(frame.Payload);
        var now = clock.Now;
        // Lag of this frame relative to the node clock, used to date each advertisement.
        var lagMs = Math.Max(0, unchecked((int)(clock.Millis32 - (frame.Timestamp + status.ClockOffset))));
        var list = new List<MeasurementEvent>(batch.Items.Count);
        foreach (var m in batch.Items)
        {
            if (string.IsNullOrEmpty(m.DeviceId)) continue;
            var time = now - (lagMs + m.AgeMs) / 1000.0;
            list.Add(new MeasurementEvent(
                status.Id,
                m.DeviceId,
                m.Rssi,
                m.HasTxPower ? m.TxPower : null,
                time,
                now,
                m.Address.Length == 6 ? m.Address.ToByteArray() : null,
                m.FindmyStatus,
                string.IsNullOrEmpty(m.Name) ? null : m.Name,
                m.AddressType == 1,
                m.Connectable,
                m.CompanyId,
                (TagNetwork)(int)m.Tracker,
                m.TrackerSeparated,
                m.TrackerInfo));
        }
        if (list.Count > 0) measurements.Write(list);
    }

    private void HandleHeartbeat(Frame frame, NodeStatus status)
    {
        var hb = Heartbeat.Parser.ParseFrom(frame.Payload);
        status.LastHeartbeat = DateTime.UtcNow;
        status.Firmware = hb.Firmware;
        if (status.OtaStatus != hb.OtaStatus && hb.OtaStatus.Length > 0) log.LogInformation("Node {Node} update: {Status}", status.Id, hb.OtaStatus);
        status.OtaStatus = hb.OtaStatus;
        if (status.ActionStatus != hb.ActionStatus && hb.ActionStatus.Length > 0)
        {
            log.LogInformation("Node {Node}: {Status}", status.Id, hb.ActionStatus);
            status.ActionStatusAt = DateTime.UtcNow;
        }
        status.ActionStatus = hb.ActionStatus;
        status.WifiRssi = hb.WifiRssi;
        status.FreeHeap = hb.FreeHeap;
        status.UptimeSeconds = hb.UptimeS;
        status.DroppedOnNode = hb.DroppedMeasurements;
        status.TrackedDevices = hb.TrackedDevices;
        var hashChanged = status.ReportedConfigHash != hb.ConfigHash;
        status.ReportedConfigHash = hb.ConfigHash;
        runtime.RaiseChanged(status);

        var (id, boot, seq, serverSeq) = (status.Id, status.BootCount, status.LastSequence, status.ServerSequence);
        dbQueue.Enqueue(async db =>
        {
            await db.Nodes.Where(n => n.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(n => n.LastBootCount, boot)
                .SetProperty(n => n.LastSequence, seq)
                .SetProperty(n => n.LastSeen, DateTime.UtcNow));
            await db.Settings.Where(x => x.Key == "seq." + id).ExecuteDeleteAsync();
            db.Settings.Add(new Setting { Key = "seq." + id, Value = serverSeq.ToString() });
            await db.SaveChangesAsync();
        });

        if (hashChanged) _ = SendConfigAsync(status.Id);
    }

    private void RequestHello(NodeStatus status, byte[] key, IPEndPoint remote)
    {
        if (DateTime.UtcNow - status.LastHelloRequest < HelloRequestInterval) return;
        status.LastHelloRequest = DateTime.UtcNow;
        status.Challenge = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
        status.ChallengeSent = DateTime.UtcNow;
        status.Endpoint ??= remote;
        var cmd = new Command { Action = Command.Types.Action.RequestHello, Challenge = status.Challenge.Value, Session = 0 };
        SendRaw(status, FrameType.Command, cmd.ToByteArray(), remote);
    }

    /// <summary>Sends the current configuration and waits for the ACK (with retries).</summary>
    public async Task<bool> SendConfigAsync(string nodeId, CancellationToken ct = default)
    {
        var status = runtime.Get(nodeId);
        if (!status.HasSession) return false;
        var gate = _configLocks.GetOrAdd(nodeId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var cfg = await configBuilder.BuildAsync(nodeId, status.Session, ct);
            if (cfg is null) return false;
            var payload = cfg.ToByteArray();
            var ack = await SendReliableAsync(status, FrameType.Config, payload, ct);
            if (ack?.Result == Ack.Types.Result.Ok) status.ReportedConfigHash = FrameCodec.ConfigHash(payload);
            return ack?.Result == Ack.Types.Result.Ok;
        }
        finally { gate.Release(); }
    }

    /// <summary>Pushes the configuration to every node with a session, e.g. after an IRK was added.</summary>
    public async Task BroadcastConfigAsync(CancellationToken ct = default)
    {
        var tasks = runtime.Nodes.Values.Where(n => n.HasSession && n.Online).Select(n => SendConfigAsync(n.Id, ct));
        await Task.WhenAll(tasks);
    }

    public async Task<Ack?> SendCommandAsync(string nodeId, Command command, CancellationToken ct = default)
    {
        var status = runtime.Get(nodeId);
        if (!status.HasSession) return null;
        command.Session = status.Session;
        return await SendReliableAsync(status, FrameType.Command, command.ToByteArray(), ct);
    }

    private async Task<Ack?> SendReliableAsync(NodeStatus status, FrameType type, byte[] payload, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<Ack>(TaskCreationOptions.RunContinuationsAsynchronously);
        var seqs = new List<uint>();
        try
        {
            foreach (var delay in RetryDelaysMs)
            {
                var seq = SendRaw(status, type, payload, status.Endpoint);
                if (seq == 0) return null;
                seqs.Add(seq);
                _awaitingAck[(status.Id, seq)] = tcs;
                var done = await Task.WhenAny(tcs.Task, Task.Delay(delay, ct));
                if (done == tcs.Task) return await tcs.Task;
            }
            return null;
        }
        finally
        {
            foreach (var s in seqs) _awaitingAck.TryRemove((status.Id, s), out _);
        }
    }

    private void SendAck(NodeStatus status, uint seq, Ack.Types.Result result)
    {
        var ack = new Ack { Session = status.Session, AckedSeq = seq, Result = result };
        SendRaw(status, FrameType.Ack, ack.ToByteArray(), status.Endpoint);
    }

    private uint SendRaw(NodeStatus status, FrameType type, byte[] payload, IPEndPoint? endpoint)
    {
        if (endpoint is null || _socket is null || !_keys.TryGetValue(status.Id, out var key)) return 0;
        uint seq;
        lock (status)
        {
            if (status.ServerSequence == 0) status.ServerSequence = LoadServerSequence(status.Id);
            seq = ++status.ServerSequence;
        }
        var frame = FrameCodec.Encode(new Frame(type, NodeId.Parse(status.Id), seq, clock.Millis32, payload), key);
        try { _socket.SendTo(frame, endpoint); }
        catch (SocketException ex) { log.LogDebug(ex, "UDP send to {Node} failed", status.Id); }
        return seq;
    }

    /// <summary>The server sequence must keep rising across server restarts; continue well above the stored value.</summary>
    private uint LoadServerSequence(string nodeId)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = db.Settings.AsNoTracking().FirstOrDefault(s => s.Key == "seq." + nodeId)?.Value;
        return uint.TryParse(stored, out var v) ? v + 100_000 : 1;
    }

    private void SetOnline(NodeStatus status, bool online)
    {
        if (status.Online == online) return;
        status.Online = online;
        if (!online) status.HasSession = false;
        log.LogInformation("Node {Node} is {State}", status.Id, online ? "online" : "offline");
        runtime.RaiseChanged(status);
    }

    private async Task WatchdogAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { return; }
            var now = DateTime.UtcNow;
            foreach (var s in runtime.Nodes.Values)
            {
                if (!s.Online || s.LastHeartbeat is null) continue;
                // Three missed heartbeats mark the node offline.
                if (now - s.LastHeartbeat.Value > TimeSpan.FromSeconds(s.HeartbeatIntervalS * 3 + 1)) SetOnline(s, false);
            }
        }
    }

    public override void Dispose()
    {
        _socket?.Dispose();
        base.Dispose();
    }
}
