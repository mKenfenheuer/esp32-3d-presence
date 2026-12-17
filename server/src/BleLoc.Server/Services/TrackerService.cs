// SPDX-License-Identifier: Apache-2.0
using BleLoc.Protocol;
using BleLoc.Protocol.V1;
using BleLoc.Server.Engine;
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Transport;
using Google.Protobuf;

namespace BleLoc.Server.Services;

/// <summary>One location tracker in or near the house, as the API and the UIs show it.</summary>
public sealed record TrackerDto(
    string Id,
    string CurrentId,
    string Network,
    string Type,
    bool Separated,
    bool Known,
    string? DeviceId,
    string? DeviceName,
    bool Alert,
    bool Present,
    string? NodeId,
    string? NodeName,
    double Rssi,
    string? RoomId,
    string? RoomName,
    string? FloorId,
    string? FloorName,
    DateTime FirstSeen,
    DateTime PresentSince,
    DateTime LastSeen,
    int AddressChanges,
    bool CanSound,
    string? SoundStatus,
    DateTime? SoundAt);

/// <summary>
/// Location trackers (AirTag and other Find My accessories, Google Find Hub, Samsung SmartTag, Tile,
/// DULT) recognized by the nodes. Uses the unwanted-tracking features of the networks: a tracker away
/// from its owner keeps its address for up to 24 hours and allows a non-owner to play a sound. Near its
/// owner it changes the address every 15 minutes; the service links a new address to a tracker that
/// vanished at the same node moments before, but only when exactly one such tracker fits.
/// </summary>
public sealed class TrackerService(EngineClock clock, NodeRuntime runtime, IServiceProvider services, ILogger<TrackerService> log)
    : IMeasurementObserver
{
    /// <summary>Gap after which a tracker counts as a new visit.</summary>
    private const double VisitGapSeconds = 30 * 60;
    /// <summary>Trackers not seen for this long are forgotten.</summary>
    private const double ForgetSeconds = 24 * 3600;
    /// <summary>A tracker counts as present while it was seen this recently.</summary>
    private const double PresentSeconds = 120;
    /// <summary>Window in which a new address can continue a vanished tracker.</summary>
    private const double HandoverMinGapSeconds = 3;
    private const double HandoverMaxGapSeconds = 10 * 60;
    private const double HandoverMaxDeltaDb = 12;
    private const int MaxTrackers = 500;

    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _byId = [];
    private readonly List<Entry> _entries = [];
    private SiteModel? _site;
    private Dictionary<string, (RoomModel? Room, FloorModel? Floor)> _nodeRooms = [];
    private double _alertSeconds = 30 * 60;

    /// <summary>Called on the localisation thread for every advertisement.</summary>
    public void OnMeasurement(MeasurementEvent m, SiteModel site)
    {
        var network = m.Tracker;
        var separated = m.TrackerSeparated;
        // Find My ids from firmware before 0.4.0 carry no tracker fields.
        if (network == TagNetwork.None && m.DeviceId.StartsWith(DeviceIds.FindMy, StringComparison.Ordinal))
        {
            network = TagNetwork.AppleFindMy;
            separated = false;
        }
        if (network == TagNetwork.None) return;

        lock (_lock)
        {
            if (!ReferenceEquals(site, _site)) UseSite(site);
            if (!_byId.TryGetValue(m.DeviceId, out var entry))
            {
                entry = Handover(m, network) ?? NewEntry(m);
                _byId[m.DeviceId] = entry;
                entry.Ids.Add(m.DeviceId);
            }
            entry.Add(m, network, separated);
            if (site.DevicesByIdentifier.TryGetValue(m.DeviceId, out var device)) entry.Device = device;
        }
    }

    private void UseSite(SiteModel site)
    {
        _site = site;
        _alertSeconds = site.Settings.TrackerAlertMinutes * 60;
        _nodeRooms = site.Nodes.ToDictionary(n => n.Id, n =>
        {
            var floor = n.FloorIndex >= 0 && n.FloorIndex < site.Floors.Count ? site.Floors[n.FloorIndex] : null;
            var room = floor?.Rooms.FirstOrDefault(r => Geometry.Contains(r.Polygon, n.X, n.Y));
            return (room, floor);
        });
    }

    private Entry NewEntry(MeasurementEvent m)
    {
        if (_entries.Count >= MaxTrackers)
        {
            var oldest = _entries.MinBy(e => e.LastSeen)!;
            Remove(oldest);
        }
        var entry = new Entry(m.DeviceId) { FirstSeen = m.Time, VisitStart = m.Time };
        _entries.Add(entry);
        return entry;
    }

    /// <summary>A new address of a tracker that just vanished at the same node, if exactly one fits.</summary>
    private Entry? Handover(MeasurementEvent m, TagNetwork network)
    {
        var type = TypeOf(network, m.TrackerInfo, m.DeviceId);
        var fits = _entries.Where(e =>
                e.Network == network && e.Type == type && e.Separated == m.TrackerSeparated
                && m.Time - e.LastSeen is >= HandoverMinGapSeconds and <= HandoverMaxGapSeconds
                && e.RssiByNode.TryGetValue(m.NodeId, out var rssi) && Math.Abs(rssi - m.Rssi) <= HandoverMaxDeltaDb)
            .Take(2)
            .ToList();
        if (fits.Count != 1) return null;
        fits[0].AddressChanges++;
        return fits[0];
    }

    private void Remove(Entry entry)
    {
        _entries.Remove(entry);
        foreach (var id in entry.Ids) _byId.Remove(id);
    }

    /// <summary>All trackers seen in the last 24 hours, present ones first.</summary>
    public IReadOnlyList<TrackerDto> List()
    {
        var now = clock.Now;
        lock (_lock)
        {
            foreach (var old in _entries.Where(e => now - e.LastSeen > ForgetSeconds).ToList()) Remove(old);
            return _entries
                .Select(e => ToDto(e, now))
                .OrderByDescending(t => t.Present)
                .ThenByDescending(t => t.Alert)
                .ThenByDescending(t => t.Rssi)
                .ToList();
        }
    }

    public TrackerDto? Get(string id)
    {
        var now = clock.Now;
        lock (_lock)
        {
            return _byId.TryGetValue(id, out var e) ? ToDto(e, now) : null;
        }
    }

    private TrackerDto ToDto(Entry e, double now)
    {
        var present = now - e.LastSeen <= PresentSeconds;
        var node = e.StrongestNode;
        var (room, floor) = node is not null && _nodeRooms.TryGetValue(node, out var r) ? r : (null, null);
        var nodeName = node is not null && _site?.NodesById.TryGetValue(node, out var n) == true ? n.Name : node;
        var known = e.Device is not null;
        var alert = !known && e.Separated && present && _alertSeconds > 0 && e.LastSeen - e.VisitStart >= _alertSeconds;
        var status = SoundStatus(e);
        return new TrackerDto(
            e.Id, e.CurrentId, NetworkName(e.Network), e.Type, e.Separated, known, e.Device?.Id, e.Device?.Name, alert, present,
            node, nodeName, Math.Round(e.MaxRssi), room?.Id, room?.Name, floor?.Id, floor?.Name,
            clock.ToUtc(e.FirstSeen), clock.ToUtc(e.VisitStart), clock.ToUtc(e.LastSeen), e.AddressChanges,
            CanSound(e) && present, status?.Text, status?.At);
    }

    /// <summary>
    /// Sound needs the non-owner service, which trackers only offer while separated from their owner.
    /// Tile and SmartTag ring only for their owner; AirPods have no such service.
    /// </summary>
    private static bool CanSound(Entry e) =>
        e.Separated && e.Address is not null
        && e.Network is TagNetwork.AppleFindMy or TagNetwork.GoogleFindHub or TagNetwork.Dult
        && e.Type != "airpods";

    /// <summary>Asks the strongest node with firmware 0.4.0 to make the tracker play a sound.</summary>
    public async Task<(bool Ok, string Message)> SoundAsync(string id, CancellationToken ct)
    {
        Entry? entry;
        byte[]? address;
        bool random;
        List<string> nodes;
        lock (_lock)
        {
            if (!_byId.TryGetValue(id, out entry)) return (false, "Unbekannter Tracker.");
            if (!CanSound(entry))
                return (false, "Dieser Tracker spielt für Fremde keinen Ton ab. Das geht nur, solange er von seinem Besitzer getrennt ist.");
            address = entry.Address;
            random = entry.AddressRandom;
            nodes = entry.RssiByNode.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).ToList();
        }
        var nodeId = nodes.FirstOrDefault(n => runtime.Nodes.TryGetValue(n, out var s) && s.Online && !s.IsEsphome && FirmwareVersion.Compare(s.Firmware, SoundFirmware) >= 0);
        if (nodeId is null) return (false, $"Kein Knoten in der Nähe kann Töne auslösen, dafür braucht er Firmware {SoundFirmware}. Aktualisiere die Knoten unter Knoten.");

        var command = new Command
        {
            Action = Command.Types.Action.TrackerSound,
            PairAddress = ByteString.CopyFrom(address!),
            PairAddressType = random ? 1u : 0u,
            Tracker = (TrackerNetwork)(int)entry.Network,
        };
        lock (_lock)
        {
            entry.SoundNode = nodeId;
            entry.SoundRequested = DateTime.UtcNow;
        }
        var ack = await services.GetRequiredService<UdpTransport>().SendCommandAsync(nodeId, command, ct);
        log.LogInformation("Tracker {Id}: sound via node {Node}: {Result}", id, nodeId, ack?.Result.ToString() ?? "no answer");
        return ack?.Result switch
        {
            Ack.Types.Result.Ok => (true, "started"),
            Ack.Types.Result.Busy => (false, "Der Knoten ist gerade beschäftigt. Bitte gleich noch einmal versuchen."),
            Ack.Types.Result.Unsupported => (false, $"Der Knoten kann noch keine Töne auslösen, dafür braucht er Firmware {SoundFirmware}."),
            null => (false, "Der Knoten hat nicht geantwortet."),
            var other => (false, $"Der Knoten konnte den Ton nicht starten ({other})."),
        };
    }

    public const string SoundFirmware = "0.4.0";

    /// <summary>Latest result the sound node reported for this tracker's address, newer than the request.</summary>
    private (string Text, DateTime At)? SoundStatus(Entry e)
    {
        if (e.SoundNode is null || e.Address is null || !runtime.Nodes.TryGetValue(e.SoundNode, out var s)) return null;
        var prefix = $"sound {Hex.Lower(e.Address)} ";
        if (s.ActionStatus is { } text && text.StartsWith(prefix, StringComparison.Ordinal) && s.ActionStatusAt >= e.SoundRequested)
            return (text[prefix.Length..], s.ActionStatusAt!.Value);
        return ("requested", e.SoundRequested!.Value);
    }

    internal static string NetworkName(TagNetwork n) => n switch
    {
        TagNetwork.AppleFindMy => "apple",
        TagNetwork.GoogleFindHub => "google",
        TagNetwork.Samsung => "samsung",
        TagNetwork.Tile => "tile",
        TagNetwork.Dult => "dult",
        _ => "none",
    };

    /// <summary>
    /// Kind of tracker. Find My: bits 4–5 of the status byte (AirGuard): 1 AirTag, 2 other Find My
    /// accessory, 3 AirPods, 0 an Apple device in offline finding. DULT: the network id.
    /// </summary>
    internal static string TypeOf(TagNetwork network, uint info, string id) => network switch
    {
        TagNetwork.AppleFindMy => ((info >> 4) & 3) switch
        {
            1 => "airtag",
            2 => "findmy_accessory",
            3 => "airpods",
            _ => "apple_device",
        },
        TagNetwork.GoogleFindHub => "findhub",
        TagNetwork.Samsung => "smarttag",
        TagNetwork.Tile => "tile",
        TagNetwork.Dult => info switch
        {
            1 => "dult_apple",
            2 => "dult_google",
            3 => "dult_samsung",
            4 => "dult_amazon",
            _ => "dult",
        },
        _ => "unknown",
    };

    private sealed class Entry(string id)
    {
        public string Id { get; } = id;
        public string CurrentId { get; private set; } = id;
        public HashSet<string> Ids { get; } = [];
        public TagNetwork Network { get; private set; }
        public string Type { get; private set; } = "unknown";
        public bool Separated { get; private set; }
        public double FirstSeen { get; init; }
        public double VisitStart { get; set; }
        public double LastSeen { get; private set; }
        public byte[]? Address { get; private set; }
        public bool AddressRandom { get; private set; }
        public int AddressChanges { get; set; }
        public DeviceModel? Device { get; set; }
        public Dictionary<string, double> RssiByNode { get; } = [];
        public Dictionary<string, double> SeenByNode { get; } = [];
        public string? SoundNode { get; set; }
        public DateTime? SoundRequested { get; set; }

        public void Add(MeasurementEvent m, TagNetwork network, bool separated)
        {
            if (LastSeen > 0 && m.Time - LastSeen > VisitGapSeconds) VisitStart = m.Time;
            LastSeen = Math.Max(LastSeen, m.Time);
            CurrentId = m.DeviceId;
            Network = network;
            Type = TypeOf(network, m.TrackerInfo, m.DeviceId);
            Separated = separated;
            if (m.Address is { Length: 6 })
            {
                Address = m.Address;
                AddressRandom = m.AddressRandom;
            }
            RssiByNode[m.NodeId] = RssiByNode.TryGetValue(m.NodeId, out var old) && m.Time - SeenByNode[m.NodeId] < 60
                ? 0.7 * old + 0.3 * m.Rssi
                : m.Rssi;
            SeenByNode[m.NodeId] = m.Time;
        }

        /// <summary>Strongest node among those that heard the tracker in the last minute.</summary>
        public string? StrongestNode
        {
            get
            {
                var recent = RssiByNode.Where(kv => LastSeen - SeenByNode[kv.Key] < 60).ToList();
                return recent.Count == 0 ? null : recent.MaxBy(kv => kv.Value).Key;
            }
        }

        public double MaxRssi
        {
            get
            {
                var node = StrongestNode;
                return node is null ? -127 : RssiByNode[node];
            }
        }
    }
}
