// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using BleLoc.Server.Infrastructure;
using Microsoft.Extensions.Options;

namespace BleLoc.Server.Services;

public sealed record HaFloor(string FloorId, string Name, int? Level = null, string? Icon = null);
public sealed record HaArea(string AreaId, string Name, string? FloorId = null, string? Icon = null);
/// <param name="NodeAreas">Node id → area id of the node's device in Home Assistant (BLE-Loc or ESPHome device).</param>
public sealed record HaRegistryUpdate(IReadOnlyList<HaFloor>? Floors, IReadOnlyList<HaArea>? Areas, IReadOnlyDictionary<string, string>? NodeAreas = null);

/// <summary>
/// Floors and areas of Home Assistant, pushed by the BLE-Loc integration. The web UI
/// offers them as selects for the HA floor of a floor and the HA area of a room.
/// Kept in the data folder, so the selects work while Home Assistant restarts.
/// </summary>
public sealed class HaRegistry
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly string _path;
    private readonly ILogger<HaRegistry> _log;
    private readonly object _lock = new();

    public HaRegistry(IOptions<BleLocOptions> options, ILogger<HaRegistry> log)
    {
        _log = log;
        _path = Path.Combine(options.Value.DataDir, "ha-registry.json");
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<Stored>(File.ReadAllText(_path), Json) is { } s)
            {
                Floors = s.Floors ?? [];
                Areas = s.Areas ?? [];
                NodeAreas = s.NodeAreas ?? new Dictionary<string, string>();
                UpdatedAt = s.UpdatedAt;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            log.LogWarning(ex, "Ignoring unreadable {Path}", _path);
        }
    }

    private sealed record Stored(IReadOnlyList<HaFloor>? Floors, IReadOnlyList<HaArea>? Areas, DateTime? UpdatedAt, IReadOnlyDictionary<string, string>? NodeAreas = null);

    public IReadOnlyList<HaFloor> Floors { get; private set; } = [];
    public IReadOnlyList<HaArea> Areas { get; private set; } = [];
    /// <summary>Area of each node's device in Home Assistant; hints where a new node hangs.</summary>
    public IReadOnlyDictionary<string, string> NodeAreas { get; private set; } = new Dictionary<string, string>();
    public DateTime? UpdatedAt { get; private set; }

    /// <summary>True once Home Assistant sent its registry at least once.</summary>
    public bool Known => UpdatedAt is not null;

    public HaFloor? Floor(string? id) => id is null ? null : Floors.FirstOrDefault(f => f.FloorId == id);
    public HaArea? Area(string? id) => id is null ? null : Areas.FirstOrDefault(a => a.AreaId == id);

    public void Update(HaRegistryUpdate update)
    {
        lock (_lock)
        {
            Floors = (update.Floors ?? []).Where(f => !string.IsNullOrWhiteSpace(f.FloorId))
                .OrderBy(f => f.Level ?? int.MaxValue).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            Areas = (update.Areas ?? []).Where(a => !string.IsNullOrWhiteSpace(a.AreaId))
                .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            NodeAreas = (update.NodeAreas ?? new Dictionary<string, string>())
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                .ToDictionary(kv => kv.Key.ToLowerInvariant(), kv => kv.Value);
            UpdatedAt = DateTime.UtcNow;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
                File.WriteAllText(_path, JsonSerializer.Serialize(new Stored(Floors, Areas, UpdatedAt, NodeAreas), Json));
            }
            catch (IOException ex)
            {
                _log.LogWarning(ex, "Could not save {Path}", _path);
            }
        }
        _log.LogInformation("Home Assistant registry: {Floors} floors, {Areas} areas", Floors.Count, Areas.Count);
    }
}

/// <summary>Model of the partial _HaSelect: a select of HA floors or areas, or a text field without a registry.</summary>
/// <param name="Fill">Name of an input that takes the chosen name while it is empty.</param>
public sealed record HaSelect(string Name, string? Value, bool Area, string? PreferFloorId = null, string? Fill = null, string? TestId = null, string? CssClass = null);
