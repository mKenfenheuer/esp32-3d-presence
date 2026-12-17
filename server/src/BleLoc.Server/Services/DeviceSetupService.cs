// SPDX-License-Identifier: Apache-2.0
using System.Collections.Concurrent;
using BleLoc.Protocol;
using BleLoc.Protocol.V1;
using BleLoc.Server.Data;
using BleLoc.Server.Services.Ui;
using BleLoc.Server.Transport;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Services;

/// <summary>How a candidate becomes a tracked device.</summary>
public static class SetupMethods
{
    /// <summary>Fixed address, iBeacon or Find My: add it right away.</summary>
    public const string Add = "add";
    /// <summary>Private address, connectable: the nearest node connects and pairs, the device confirms.</summary>
    public const string Pair = "pair";
    /// <summary>Private address the node cannot connect to: the device pairs with the node in its Bluetooth settings.</summary>
    public const string Phone = "phone";
}

/// <summary>A device the nodes receive right now and that is not tracked yet.</summary>
public sealed record SetupCandidate(
    string Id, string Label, string? Name, string? Vendor, string Kind, string Method, bool CanPhonePair,
    double Rssi, string? NodeId, string? NodeName, DateTime LastSeen, bool CanNodePair = false);

/// <summary>What the user entered for the new device. Kind is "person" or "item".</summary>
public sealed record SetupRequest(string CandidateId, string? Name, string? Kind, string? Person, string? Icon, string? Method = null, string? NodeId = null);

/// <summary>State of one setup, polled by the UI.</summary>
public sealed record SetupStatus(string Id, string State, string Method, string? NodeId, string? NodeName, string? DeviceId, string? DeviceName, string? Error,
    string? Hint = null, int Attempts = 1);

/// <summary>
/// Adding a device in a few clicks: a scan session makes the nodes report names,
/// manufacturers and connectable advertisements (active scanning), the user picks
/// a device by name, and the nearest node pairs with it to fetch its IRK. The
/// device is created as soon as the key arrives.
/// </summary>
public sealed class DeviceSetupService(
    IServiceProvider services,
    IServiceScopeFactory scopes,
    LocalizationService localization,
    EnrollmentService enrollment,
    NodeRuntime runtime,
    ILogger<DeviceSetupService> log) : BackgroundService
{
    public static readonly TimeSpan ScanDuration = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan CandidateAge = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan PairTimeout = TimeSpan.FromSeconds(90);
    /// <summary>
    /// How long a node keeps asking a device that accepts no connection. A watch connected to a phone
    /// (Pebble) opens up only about a minute after the phone turned Bluetooth off.
    /// </summary>
    internal static TimeSpan RetryWindow { get; set; } = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan RetryPause = TimeSpan.FromSeconds(2);

    private readonly ConcurrentDictionary<string, Setup> _setups = new();
    private readonly object _lock = new();
    private DateTime _scanUntil = DateTime.MinValue;
    private bool _scanApplied;

    /// <summary>True while nodes report names and details for the device setup.</summary>
    public bool ScanActive => DateTime.UtcNow < _scanUntil;

    public DateTime ScanUntil => _scanUntil;

    /// <summary>Starts or extends the scan session.</summary>
    public async Task StartScanAsync(CancellationToken ct = default)
    {
        bool changed;
        lock (_lock)
        {
            changed = !ScanActive;
            _scanUntil = DateTime.UtcNow + ScanDuration;
        }
        if (changed) await ApplyAsync(true, ct);
    }

    /// <summary>Ends the scan session early (dialog closed).</summary>
    public async Task StopScanAsync(CancellationToken ct = default)
    {
        bool changed;
        lock (_lock)
        {
            changed = ScanActive;
            _scanUntil = DateTime.MinValue;
        }
        if (changed) await ApplyAsync(false, ct);
    }

    private async Task ApplyAsync(bool on, CancellationToken ct)
    {
        _scanApplied = on;
        log.LogInformation("Device scan {State}", on ? "started" : "ended");
        try { await services.GetRequiredService<UdpTransport>().BroadcastConfigAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Sending the scan config failed"); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (_scanApplied && !ScanActive) await ApplyAsync(false, stoppingToken);
            foreach (var (id, setup) in _setups)
            {
                if (DateTime.UtcNow - setup.Started > TimeSpan.FromMinutes(30)) _setups.TryRemove(id, out _);
            }
        }
    }

    /// <summary>Untracked devices the nodes received in the last seconds, strongest first.</summary>
    public IReadOnlyList<SetupCandidate> Candidates()
    {
        var names = NodeNames();
        var cutoff = DateTime.UtcNow - CandidateAge;
        return localization.Nearby
            .Where(n => n.LastSeen >= cutoff && !n.Id.StartsWith(DeviceIds.Irk, StringComparison.Ordinal) && !IsNodeRadio(n.Id)
                && !DeviceIds.IsRotatingTracker(n.Id))
            .Select(n => ToCandidate(n, names))
            .OrderByDescending(c => c.Name is not null)
            .ThenByDescending(c => c.Rssi)
            .Take(80)
            .ToList();
    }

    /// <summary>
    /// A BLE-Loc node's own advertisement (identify beacon, enrollment): the ESP32 derives its Bluetooth
    /// address from the base MAC (the node id) plus 2, other chips use up to plus 3.
    /// </summary>
    private bool IsNodeRadio(string id)
    {
        if (!id.StartsWith(DeviceIds.Mac, StringComparison.Ordinal)) return false;
        if (!ulong.TryParse(id.AsSpan(DeviceIds.Mac.Length), System.Globalization.NumberStyles.HexNumber, null, out var address)) return false;
        foreach (var node in runtime.Nodes.Keys)
        {
            if (!ulong.TryParse(node, System.Globalization.NumberStyles.HexNumber, null, out var baseMac)) continue;
            if (address >= baseMac && address - baseMac <= 3) return true;
        }
        return false;
    }

    private static SetupCandidate ToCandidate(NearbyDto n, IReadOnlyDictionary<string, string?> names)
    {
        var kind = DeviceIds.Kind(n.Id) switch
        {
            DeviceIds.Rpa => "private",
            DeviceIds.IBeacon => "ibeacon",
            DeviceIds.FindMy => "findmy",
            _ => "fixed",
        };
        var vendor = Vendors.Name(n.CompanyId);
        // Devices that cannot start a pairing themselves (a Pebble, many watches) need the node to
        // connect; phones pair best from their Bluetooth settings. Both stay available for private
        // addresses; Connectable (firmware 0.3.1) only picks the more likely one.
        var canNodePair = kind == "private" && PairAddress(n) is not null;
        var method = kind != "private" ? SetupMethods.Add : n.Connectable && canNodePair ? SetupMethods.Pair : SetupMethods.Phone;
        var label = n.Name ?? kind switch
        {
            "ibeacon" => "iBeacon",
            "findmy" => "Find-My-Tag",
            _ => vendor is null ? "Unbekanntes Gerät" : $"{vendor}-Gerät",
        };
        string? nodeName = null;
        if (n.StrongestNode is not null && names.TryGetValue(n.StrongestNode, out var nn)) nodeName = string.IsNullOrEmpty(nn) ? n.StrongestNode : nn;
        return new SetupCandidate(n.Id, label, n.Name, vendor, kind, method, kind == "private", n.MaxRssi, n.StrongestNode, nodeName, n.LastSeen, canNodePair);
    }

    /// <summary>Node firmware that can pair as central (Command PAIR).</summary>
    public const string PairFirmware = "0.3.2";

    /// <summary>Strongest online node that receives the device and can pair as central.</summary>
    private string? PairingNode(NearbyDto n) => (n.RssiByNode ?? new Dictionary<string, double>())
        .OrderByDescending(kv => kv.Value)
        .Select(kv => kv.Key)
        .FirstOrDefault(id => runtime.Nodes.TryGetValue(id, out var s) && s.Online && !s.IsEsphome && FirmwareVersion.Compare(s.Firmware, PairFirmware) >= 0);

    /// <summary>Strongest online node that receives the device and runs the BLE-Loc firmware (ENROLL_START).</summary>
    private string? EnrollingNode(NearbyDto n) => (n.RssiByNode ?? new Dictionary<string, double>())
        .OrderByDescending(kv => kv.Value)
        .Select(kv => kv.Key)
        .FirstOrDefault(id => runtime.Nodes.TryGetValue(id, out var s) && s.Online && !s.IsEsphome);

    /// <summary>Address to connect to: reported by the node, or taken from an rpa:/mac: id (older firmware).</summary>
    private static (string Hex, bool Random)? PairAddress(NearbyDto n)
    {
        if (n.Address is { Length: 12 } hex) return (hex, n.AddressRandom || n.Id.StartsWith(DeviceIds.Rpa, StringComparison.Ordinal));
        foreach (var prefix in new[] { DeviceIds.Rpa, DeviceIds.Mac })
        {
            if (!n.Id.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var rest = n.Id[prefix.Length..];
            if (rest.Length == 12 && rest.All(Uri.IsHexDigit)) return (rest, prefix == DeviceIds.Rpa);
        }
        return null;
    }

    /// <summary>Starts the setup of a candidate. Fixed addresses finish at once.</summary>
    public async Task<SetupStatus> StartAsync(SetupRequest request, CancellationToken ct = default)
    {
        var nearby = localization.Nearby.FirstOrDefault(n => n.Id == request.CandidateId)
            ?? throw new SetupException("Das Gerät ist nicht mehr in Reichweite. Bitte erneut suchen.");
        var names = NodeNames();
        var candidate = ToCandidate(nearby, names);
        var method = request.Method switch
        {
            SetupMethods.Phone when candidate.CanPhonePair => SetupMethods.Phone,
            SetupMethods.Pair when candidate.CanNodePair => SetupMethods.Pair,
            _ => candidate.Method,
        };
        var name = string.IsNullOrWhiteSpace(request.Name) ? candidate.Label : request.Name.Trim();
        var kind = Enum.TryParse<DeviceKind>(request.Kind, true, out var k) ? k : candidate.Kind == "private" ? DeviceKind.Person : DeviceKind.Item;
        var icon = !string.IsNullOrWhiteSpace(request.Icon) ? request.Icon.Trim() : DefaultIcon(candidate, name);
        var setup = new Setup(Guid.NewGuid().ToString("N")[..12], method, name, kind, Blank(request.Person), icon, DateTime.UtcNow) { CandidateId = nearby.Id };

        if (method == SetupMethods.Add)
        {
            var id = await CreateDeviceAsync(setup, nearby.Id, null, ct);
            setup.Finish(id);
            _setups[setup.Id] = setup;
            return Status(setup);
        }

        var nodeId = request.NodeId
            ?? (method == SetupMethods.Pair ? PairingNode(nearby) : EnrollingNode(nearby))
            ?? candidate.NodeId
            ?? throw new SetupException("Kein Knoten empfängt das Gerät.");
        var node = runtime.Get(nodeId);
        if (!node.Online) throw new SetupException("Der Knoten ist offline.");
        if (node.IsEsphome) throw new SetupException("ESPHome-Geräte messen nur und können nicht koppeln. Wähle einen Knoten mit BLE-Loc-Firmware.");
        setup.NodeId = nodeId;
        setup.NodeName = names.TryGetValue(nodeId, out var nodeName) && !string.IsNullOrEmpty(nodeName) ? nodeName : nodeId;
        // Bonding happens later; take only results from after this point. Both times come from this
        // server's clock, so no margin: a margin would hand a pairing the key of the one just before.
        setup.Since = DateTime.UtcNow;

        setup.Address = PairAddress(nearby);
        var ack = await SendStartAsync(setup, ct);
        if (ack is null) throw new SetupException($"Der Knoten {setup.NodeName} hat nicht geantwortet.");
        switch (ack.Result)
        {
            case Ack.Types.Result.Ok:
                break;
            case Ack.Types.Result.Unsupported:
                throw new SetupException(method == SetupMethods.Pair
                    ? $"Der Knoten {setup.NodeName} kann noch nicht selbst koppeln, dafür braucht er Firmware 0.3.2 oder neuer. Aktualisiere ihn unter Knoten."
                    : $"Der Knoten {setup.NodeName} unterstützt das Einlernen nicht.");
            case Ack.Types.Result.Busy:
                throw new SetupException($"Der Knoten {setup.NodeName} ist gerade beschäftigt. Bitte gleich noch einmal versuchen.");
            default:
                throw new SetupException($"Der Knoten {setup.NodeName} konnte das Koppeln nicht starten ({ack.Result}).");
        }
        _setups[setup.Id] = setup;
        return Status(setup);
    }

    /// <summary>Sends the pairing (PAIR) or enrollment (ENROLL_START) command of a setup to its node.</summary>
    private async Task<Ack?> SendStartAsync(Setup setup, CancellationToken ct)
    {
        var command = setup.Method == SetupMethods.Pair
            ? new Command
            {
                Action = Command.Types.Action.Pair,
                PairAddress = ByteString.CopyFrom(Convert.FromHexString(setup.Address!.Value.Hex)),
                PairAddressType = setup.Address.Value.Random ? 1u : 0u,
                EnrollTimeoutS = (uint)PairTimeout.TotalSeconds,
            }
            : new Command
            {
                Action = Command.Types.Action.EnrollStart,
                EnrollName = "BLE-Loc",  // the name the device shows in its Bluetooth list
                EnrollTimeoutS = (uint)PairTimeout.TotalSeconds,
            };
        enrollment.Attempt(setup.NodeId!);
        return await services.GetRequiredService<UdpTransport>().SendCommandAsync(setup.NodeId!, command, ct);
    }

    /// <summary>True for a failure the device causes by accepting no connection right now.</summary>
    internal static bool Unreachable(string error) => error.Split(' ', 2)[0] is "connect" or "timeout";

    /// <summary>Checks a running setup; creates the device when the node delivered the key.</summary>
    public async Task<SetupStatus?> PollAsync(string id, CancellationToken ct = default)
    {
        if (!_setups.TryGetValue(id, out var setup)) return null;
        if (setup.State != "waiting") return Status(setup);
        if (!await setup.Gate.WaitAsync(0, ct)) return Status(setup);
        try
        {
            await PollLockedAsync(setup, ct);
        }
        finally
        {
            setup.Gate.Release();
        }
        return Status(setup);
    }

    private async Task PollLockedAsync(Setup setup, CancellationToken ct)
    {
        if (setup.State != "waiting") return;
        if (setup.RetryAt is { } retryAt)
        {
            if (DateTime.UtcNow < retryAt) return;
            await RetryAsync(setup, ct);
            return;
        }
        var result = enrollment.Recent.FirstOrDefault(e => e.NodeId == setup.NodeId && e.ReceivedAt >= setup.Since);
        if (result is { Failed: true })
        {
            if (Unreachable(result.Error!) && DateTime.UtcNow - setup.Started < RetryWindow)
            {
                // The device sends only non-connectable advertisements, mostly because it is connected to
                // a phone. Keep asking: it opens up once the phone has turned Bluetooth off.
                setup.Hint = UnreachableHint;
                setup.RetryAt = DateTime.UtcNow + RetryPause;
                log.LogInformation("Setup {Id}: {Error} on attempt {Attempt}, retrying", setup.Id, result.Error, setup.Attempts);
            }
            else
            {
                setup.Fail(PairFailure(result.Error!, setup.NodeName));
            }
        }
        else if (result is not null)
        {
            try
            {
                string identifier;
                byte[]? irk = null;
                if (result.IrkHex is not null)
                {
                    irk = Convert.FromHexString(result.IrkHex);
                    identifier = DeviceIds.ForIrk(ScenarioImporter.IrkId(irk));
                }
                else
                {
                    identifier = DeviceIds.Mac + result.AddressHex;
                }
                setup.Finish(await CreateDeviceAsync(setup, identifier, irk, ct));
            }
            catch (SetupException ex)
            {
                setup.Fail(ex.Message);
            }
        }
        else if (DateTime.UtcNow - setup.Since > PairTimeout)
        {
            setup.Fail(setup.Method == SetupMethods.Pair
                ? "Das Gerät hat das Koppeln nicht bestätigt. Prüfe, ob eine Kopplungsanfrage erschienen ist, oder koppel über die Bluetooth-Einstellungen."
                : "Das Gerät hat sich nicht mit dem Knoten gekoppelt.");
        }
    }

    /// <summary>Starts the next attempt; a busy or silent node gets asked again shortly.</summary>
    private async Task RetryAsync(Setup setup, CancellationToken ct)
    {
        // The address may have rotated within the session; a resolvable address stays the same id.
        var nearby = localization.Nearby.FirstOrDefault(n => n.Id == setup.CandidateId);
        if (nearby is not null && PairAddress(nearby) is { } address) setup.Address = address;
        var since = DateTime.UtcNow;
        var ack = await SendStartAsync(setup, ct);
        if (ack?.Result == Ack.Types.Result.Ok)
        {
            setup.Since = since;
            setup.RetryAt = null;
            setup.Attempts++;
        }
        else if (DateTime.UtcNow - setup.Started >= RetryWindow)
        {
            setup.Fail(PairFailure("connect", setup.NodeName));
        }
        else
        {
            setup.RetryAt = DateTime.UtcNow + RetryPause;
        }
    }

    internal const string UnreachableHint =
        "Das Gerät nimmt gerade keine Verbindung an, meist weil es mit dem Handy verbunden ist. Schalte Bluetooth am Handy aus, "
        + "in den Einstellungen und nicht im Kontrollzentrum. Nach etwa einer Minute gibt das Gerät die Verbindung frei. "
        + "BLE-Loc versucht es so lange weiter, danach Bluetooth am Handy wieder einschalten.";

    /// <summary>User-facing text for the reason a node reports with a failed pairing as central.</summary>
    internal static string PairFailure(string error, string? nodeName)
    {
        var node = string.IsNullOrEmpty(nodeName) ? "Der Knoten" : $"Der Knoten {nodeName}";
        var parts = error.Split(' ', 2);
        return parts[0] switch
        {
            // BLE_HS_ETIMEOUT (13): nobody answered the connection request.
            "connect" or "timeout" => $"{node} erreicht das Gerät nicht, es nimmt keine Verbindung an. Meist ist es noch mit dem Handy verbunden. "
                + "Schalte Bluetooth am Handy in den Einstellungen aus, warte etwa eine Minute und starte das Koppeln erneut. Danach Bluetooth wieder einschalten. "
                + "Hilft das nicht, bring das Gerät näher an einen Knoten.",
            "rejected" => $"Das Gerät hat das Koppeln abgelehnt ({error}). Bestätige die Anfrage auf dem Gerät oder koppel über seine Bluetooth-Einstellungen.",
            "disconnected" => $"Das Gerät hat die Verbindung vor dem Koppeln getrennt ({error}). Öffne auf dem Gerät die Bluetooth-Einstellungen und versuche es erneut.",
            _ => $"{node} konnte nicht koppeln ({error}).",
        };
    }

    /// <summary>Stops a running setup (dialog closed).</summary>
    public async Task CancelAsync(string id, CancellationToken ct = default)
    {
        if (!_setups.TryRemove(id, out var setup) || setup.State != "waiting" || setup.NodeId is null) return;
        await services.GetRequiredService<UdpTransport>().SendCommandAsync(setup.NodeId, new Command { Action = Command.Types.Action.EnrollStop }, ct);
    }

    private async Task<string> CreateDeviceAsync(Setup setup, string identifier, byte[]? irk, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var existing = await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Identifier == identifier, ct);
        if (existing is not null) throw new SetupException($"Dieses Gerät ist bereits als „{existing.Name}“ eingelernt.");
        var device = new TrackedDevice
        {
            Name = setup.Name, Kind = setup.Kind, Person = setup.Person, Icon = setup.Icon,
            Identifier = identifier, Irk = irk, HistoryEnabled = true, Enabled = true,
        };
        if (identifier.StartsWith(DeviceIds.FindMy, StringComparison.Ordinal)) device.Kind = DeviceKind.Item;
        var baseId = Slug.From(device.Name);
        device.Id = baseId;
        for (var i = 2; await db.Devices.AnyAsync(d => d.Id == device.Id, ct); i++) device.Id = $"{baseId}_{i}";
        db.Devices.Add(device);
        await db.SaveChangesAsync(ct);
        await scope.ServiceProvider.GetRequiredService<SiteModelProvider>().RebuildAsync(ct);
        if (irk is not null) _ = services.GetRequiredService<UdpTransport>().BroadcastConfigAsync(CancellationToken.None);
        log.LogInformation("Device {Name} added as {Identifier}", device.Name, identifier);
        return device.Id;
    }

    private Dictionary<string, string?> NodeNames()
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return db.Nodes.AsNoTracking().Select(n => new { n.Id, n.Name }).ToDictionary(n => n.Id, n => (string?)n.Name);
    }

    private static string DefaultIcon(SetupCandidate c, string name)
    {
        if (IsWatch(name) || IsWatch(c.Name) || c.Vendor is "Garmin" or "Amazfit") return "mdi:watch";
        if (c.Kind == "findmy") return "mdi:tag-search";
        return c.Kind == "private" ? "mdi:cellphone" : "mdi:tag";
    }

    private static readonly string[] WatchWords = ["watch", "uhr", "pebble", "band", "fitbit", "garmin", "forerunner", "fenix", "amazfit", "galaxy fit", "mi smart"];

    internal static bool IsWatch(string? name) => name is not null && WatchWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private SetupStatus Status(Setup s) => new(s.Id, s.State, s.Method, s.NodeId, s.NodeName, s.DeviceId, s.Name, s.Error,
        s.State == "waiting" ? s.Hint : null, s.Attempts);

    private sealed class Setup(string id, string method, string name, DeviceKind kind, string? person, string icon, DateTime started)
    {
        public string Id { get; } = id;
        public string Method { get; } = method;
        public string Name { get; } = name;
        public DeviceKind Kind { get; } = kind;
        public string? Person { get; } = person;
        public string Icon { get; } = icon;
        public DateTime Started { get; } = started;
        public DateTime Since { get; set; } = started;
        public string? NodeId { get; set; }
        public string? NodeName { get; set; }
        public string? CandidateId { get; init; }
        public (string Hex, bool Random)? Address { get; set; }
        public DateTime? RetryAt { get; set; }
        public int Attempts { get; set; } = 1;
        public string? Hint { get; set; }
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public string State { get; private set; } = "waiting";
        public string? DeviceId { get; private set; }
        public string? Error { get; private set; }

        public void Finish(string deviceId)
        {
            State = "done";
            DeviceId = deviceId;
        }

        public void Fail(string error)
        {
            State = "failed";
            Error = error;
        }
    }
}

public sealed class SetupException(string message) : Exception(message);

/// <summary>Names for the Bluetooth company ids that phones, watches and tags use most.</summary>
public static class Vendors
{
    private static readonly Dictionary<uint, string> Names = new()
    {
        [0x004C] = "Apple",
        [0x0075] = "Samsung",
        [0x00E0] = "Google",
        [0x0006] = "Microsoft",
        [0x0087] = "Garmin",
        [0x0157] = "Amazfit",
        [0x027D] = "Huawei",
        [0x038F] = "Xiaomi",
        [0x0171] = "Amazon",
        [0x012D] = "Sony",
        [0x0499] = "Ruuvi",
        [0x0059] = "Nordic",
        [0x02E5] = "Espressif",
        [0x009E] = "Bose",
        [0x0BA9] = "Shelly",
    };

    public static string? Name(uint companyId) => companyId != 0 && Names.TryGetValue(companyId, out var n) ? n : null;
}
