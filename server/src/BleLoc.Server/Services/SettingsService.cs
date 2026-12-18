// SPDX-License-Identifier: Apache-2.0
using System.Security.Cryptography;
using System.Text.Json;
using BleLoc.Server.Data;
using BleLoc.Server.Engine;
using BleLoc.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BleLoc.Server.Services;

/// <summary>Key/value settings in SQLite with an in-memory cache.</summary>
public sealed class SettingsService(IServiceScopeFactory scopes, IOptions<BleLocOptions> options)
{
    public const string ServerIdKey = "server.id";
    public const string EngineKey = "engine";
    public const string RetentionKey = "history.retentionDays";
    public const string ReportRpaKey = "nodes.reportUnresolvedRpa";
    public const string IgnorePrefixesKey = "nodes.ignorePrefixes";
    public const string AppApiKeyKey = "ha.appApiKey";

    private readonly Dictionary<string, string> _cache = [];
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _loaded;

    public event Action? Changed;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            _cache.Clear();
            foreach (var s in await db.Settings.AsNoTracking().ToListAsync(ct)) _cache[s.Key] = s.Value;
            _loaded = true;
        }
        finally { _gate.Release(); }

        if (Get(ServerIdKey) is null) await SetAsync(ServerIdKey, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4)), ct);
    }

    public string? Get(string key)
    {
        if (!_loaded) LoadAsync().GetAwaiter().GetResult();
        lock (_cache) return _cache.TryGetValue(key, out var v) ? v : null;
    }

    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var s = await db.Settings.FindAsync([key], ct);
            if (s is null) db.Settings.Add(new Setting { Key = key, Value = value });
            else s.Value = value;
            await db.SaveChangesAsync(ct);
        }
        lock (_cache) _cache[key] = value;
        Changed?.Invoke();
    }

    public string ServerId => Get(ServerIdKey) ?? "00000000";
    public string ServerName => options.Value.ServerName;

    public int HistoryRetentionDays =>
        int.TryParse(Get(RetentionKey), out var d) && d > 0 ? d : options.Value.HistoryRetentionDays;

    public bool ReportUnresolvedRpa => Get(ReportRpaKey) == "true";

    public IReadOnlyList<string> IgnorePrefixes =>
        (Get(IgnorePrefixesKey) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public EngineSettings Engine
    {
        get
        {
            var json = Get(EngineKey);
            if (string.IsNullOrEmpty(json)) return new EngineSettings();
            try
            {
                return Migrate(JsonSerializer.Deserialize<EngineSettings>(json) ?? new EngineSettings());
            }
            catch (JsonException) { return new EngineSettings(); }
        }
    }

    /// <summary>Saving the settings page stored every value, the room switch defaults before 0.7.3 included.</summary>
    internal static EngineSettings Migrate(EngineSettings stored)
    {
        if (stored.RoomSwitchHoldSeconds == EngineSettings.LegacyRoomSwitchHoldSeconds)
            stored = stored with { RoomSwitchHoldSeconds = EngineSettings.DefaultRoomSwitchHoldSeconds };
        if (stored.RoomSwitchShare == EngineSettings.LegacyRoomSwitchShare)
            stored = stored with { RoomSwitchShare = EngineSettings.DefaultRoomSwitchShare };
        return stored;
    }

    public Task SetEngineAsync(EngineSettings settings, CancellationToken ct = default)
        => SetAsync(EngineKey, JsonSerializer.Serialize(settings), ct);
}
