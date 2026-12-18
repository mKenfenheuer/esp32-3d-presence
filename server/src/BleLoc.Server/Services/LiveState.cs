// SPDX-License-Identifier: Apache-2.0
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using BleLoc.Server.Engine;
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Transport;

namespace BleLoc.Server.Services;

// API objects, see docs/api.md. Serialised with snake_case names.

public sealed record InfoDto(string Id, string Name, string Version);

public sealed record FloorDto(string Id, string Name, int Level, string? HaFloorId);

public sealed record DeviceDto(
    string Id, string Name, string Kind, string? Person, string Icon, bool Home,
    string? RoomId, string? RoomName, string? HaAreaId, string? FloorId, string? FloorName,
    double? X, double? Y, double? Z, double? Uncertainty, double Confidence, DateTime? LastSeen);

public sealed record RoomDto(string Id, string Name, string FloorId, string? HaAreaId, bool Occupied, int PersonCount, IReadOnlyList<string> Devices);

/// <summary>Node for the API and the live stream. FirmwareLatest is the newest image for its board, if the server has one.</summary>
public sealed record NodeDto(string Id, string Name, string? RoomId, bool Online, string? Firmware, int? WifiRssi, DateTime? LastSeen,
    string? Board = null, string? FirmwareLatest = null, bool UpdateAvailable = false, string? OtaStatus = null);

public sealed record SnapshotDto(InfoDto Server, IReadOnlyList<FloorDto> Floors, IReadOnlyList<RoomDto> Rooms, IReadOnlyList<DeviceDto> Devices, IReadOnlyList<NodeDto> Nodes);

/// <summary>Event for live clients (web UI, API WebSocket).</summary>
public sealed record LiveEvent(string Type, object? Data);

/// <summary>
/// Current positions, room occupancy and node states as the clients see them. Everything
/// that leaves the server (SignalR, REST, WebSocket) is built here.
/// </summary>
public sealed class LiveState
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private readonly SiteModelProvider _site;
    private readonly SettingsService _settings;
    private readonly NodeRuntime _runtime;
    private readonly EngineClock _clock;
    private readonly FirmwareService _firmware;
    private readonly ConcurrentDictionary<string, DeviceEstimate> _estimates = new();
    private readonly ConcurrentDictionary<string, RoomDto> _rooms = new();
    private readonly object _roomLock = new();

    /// <summary>Latest engine estimate of a device, or null.</summary>
    public DeviceEstimate? Estimate(string deviceId) => _estimates.TryGetValue(deviceId, out var e) ? e : null;

    public LiveState(SiteModelProvider site, SettingsService settings, NodeRuntime runtime, EngineClock clock, FirmwareService firmware)
    {
        _firmware = firmware;
        _site = site;
        _settings = settings;
        _runtime = runtime;
        _clock = clock;
        _site.Changed += _ =>
        {
            RecomputeRooms(raise: true);
            Publish(new LiveEvent("config_changed", null));
        };
        _runtime.StatusChanged += s =>
        {
            var dto = Node(s.Id);
            if (dto is not null) Publish(new LiveEvent("node", dto));
        };
    }

    public event Action<LiveEvent>? Event;

    public static string Version => typeof(LiveState).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public InfoDto Info => new(_settings.ServerId, _settings.ServerName, Version);

    public IReadOnlyDictionary<string, DeviceEstimate> Estimates => _estimates;

    public void Publish(LiveEvent e) => Event?.Invoke(e);

    /// <summary>Called by the localisation service with each new estimate.</summary>
    public void Update(DeviceEstimate estimate)
    {
        _estimates.TryGetValue(estimate.DeviceId, out var previous);
        _estimates[estimate.DeviceId] = estimate;
        var dto = Device(estimate.DeviceId);
        if (dto is not null) Publish(new LiveEvent("device", dto));
        if (previous?.RoomId != estimate.RoomId || previous?.Home != estimate.Home) RecomputeRooms(raise: true);
    }

    public SnapshotDto Snapshot()
    {
        var site = _site.Current;
        return new SnapshotDto(
            Info,
            site.Floors.Select(f => new FloorDto(f.Id, f.Name, f.Level, f.HaFloorId)).ToList(),
            Rooms(),
            Devices(),
            Nodes());
    }

    public IReadOnlyList<DeviceDto> Devices() => _site.Current.DevicesById.Keys.Select(Device).OfType<DeviceDto>().OrderBy(d => d.Name).ToList();

    public DeviceDto? Device(string id)
    {
        var site = _site.Current;
        if (!site.DevicesById.TryGetValue(id, out var d)) return null;
        _estimates.TryGetValue(id, out var e);
        var room = e?.RoomId is null ? null : site.Rooms.FirstOrDefault(r => r.Id == e.RoomId);
        // The room holds back short excursions while the particle cloud's floor follows at once;
        // a stair crossing would otherwise show an upstairs room on the ground floor.
        var fi = room?.FloorIndex ?? e?.FloorIndex;
        var floor = fi is int i && i >= 0 && i < site.Floors.Count && e is { Home: true } ? site.Floors[i] : null;
        var home = e?.Home ?? false;
        return new DeviceDto(
            d.Id, d.Name, d.Kind == Data.DeviceKind.Person ? "person" : "item", d.Person, d.Icon, home,
            room?.Id, room?.Name, room?.HaAreaId, floor?.Id, floor?.Name,
            home ? Round(e?.X) : null, home ? Round(e?.Y) : null, home ? Round(e?.Z) : null, home ? Round(e?.Uncertainty) : null,
            Math.Round(e?.Confidence ?? 0, 2),
            e is null || double.IsInfinity(e.LastSeen) ? null : _clock.ToUtc(e.LastSeen));
    }

    public IReadOnlyList<RoomDto> Rooms()
    {
        if (_rooms.IsEmpty) RecomputeRooms(raise: false);
        var order = _site.Current.Rooms.Select(r => r.Id).ToList();
        return _rooms.Values.OrderBy(r => order.IndexOf(r.Id)).ToList();
    }

    public IReadOnlyList<NodeDto> Nodes()
        => _runtime.Nodes.Keys.Select(Node).OfType<NodeDto>().OrderBy(n => n.Name).ToList();

    /// <summary>Names and rooms of nodes come from the site model; nodes without placement have no room.</summary>
    public NodeDto? Node(string id)
    {
        if (!_runtime.Nodes.TryGetValue(id, out var s)) return null;
        var site = _site.Current;
        site.NodesById.TryGetValue(id, out var node);
        string? roomId = null;
        if (node is not null)
        {
            var floor = site.Floors[node.FloorIndex];
            var r = floor.CellRoom[floor.Cell(node.X, node.Y)];
            if (r >= 0) roomId = site.Rooms[r].Id;
        }
        var name = node?.Name ?? (NodeNames.TryGetValue(id, out var n) ? n : id);
        var latest = _firmware.Latest(s.Board);
        return new NodeDto(id, name, roomId, s.Online, s.Firmware, s.WifiRssi, s.LastSeen, s.Board, latest?.Version,
            _firmware.UpdateFor(s.Board, s.Firmware) is not null, string.IsNullOrEmpty(s.OtaStatus) ? null : s.OtaStatus);
    }

    /// <summary>Names of nodes that are not placed yet, maintained by the node controller and startup.</summary>
    public ConcurrentDictionary<string, string> NodeNames { get; } = new();

    private void RecomputeRooms(bool raise)
    {
        var site = _site.Current;
        lock (_roomLock)
        {
            var seen = new HashSet<string>();
            foreach (var room in site.Rooms)
            {
                seen.Add(room.Id);
                var inRoom = _estimates.Values.Where(e => e.Home && e.RoomId == room.Id && site.DevicesById.ContainsKey(e.DeviceId)).ToList();
                var persons = inRoom.Count(e => site.DevicesById[e.DeviceId].Kind == Data.DeviceKind.Person);
                var dto = new RoomDto(room.Id, room.Name, site.Floors[room.FloorIndex].Id, room.HaAreaId, persons > 0, persons,
                    inRoom.Select(e => e.DeviceId).OrderBy(x => x).ToList());
                if (_rooms.TryGetValue(room.Id, out var old) && old.Occupied == dto.Occupied && old.PersonCount == dto.PersonCount
                    && old.Devices.SequenceEqual(dto.Devices) && old.Name == dto.Name && old.HaAreaId == dto.HaAreaId) continue;
                _rooms[room.Id] = dto;
                if (raise) Publish(new LiveEvent("room", dto));
            }
            foreach (var id in _rooms.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                _rooms.TryRemove(id, out _);
                if (raise) Publish(new LiveEvent("removed", new { kind = "room", id }));
            }
        }
    }

    private static double? Round(double? v) => v is null ? null : Math.Round(v.Value, 2);
}
