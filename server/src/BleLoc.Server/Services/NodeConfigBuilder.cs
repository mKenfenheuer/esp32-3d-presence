// SPDX-License-Identifier: Apache-2.0
using BleLoc.Protocol.V1;
using BleLoc.Server.Data;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Services;

/// <summary>Builds the CONFIG payload for a node from the database and settings.</summary>
public sealed class NodeConfigBuilder(IServiceScopeFactory scopes, SettingsService settings)
{
    public const int MaxIrks = 24;

    public async Task<Config?> BuildAsync(string nodeId, uint session, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var node = await db.Nodes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == nodeId, ct);
        if (node is null) return null;
        var irkDevices = await db.Devices.AsNoTracking()
            .Where(d => d.Enabled && d.Irk != null && d.Identifier.StartsWith("irk:"))
            .OrderBy(d => d.Identifier)
            .Take(MaxIrks)
            .ToListAsync(ct);

        var engine = settings.Engine;
        // While a device is being added, nodes report names and details and scan actively.
        var scan = scope.ServiceProvider.GetService<DeviceSetupService>()?.ScanActive ?? false;
        var cfg = new Config
        {
            Session = session,
            Name = Truncate(string.IsNullOrEmpty(node.Name) ? node.Id : node.Name, 31),
            MinRssi = -100,
            FlushIntervalMs = 50,
            HeartbeatIntervalS = 10,
            ReportUnresolvedRpa = settings.ReportUnresolvedRpa || scan,
            ReportNames = scan,
            BeaconEnabled = true,
            BeaconUuid = ByteString.CopyFrom(engine.BeaconUuid.ToByteArray(bigEndian: true)),
            BeaconMajor = (uint)node.BeaconMajor,
            BeaconMinor = (uint)node.BeaconMinor,
            BeaconTxRefRssi = (int)Math.Round(engine.BeaconTxRefRssi),
            ForgetMs = 150_000,
            LedEnabled = node.LedEnabled,
        };
        foreach (var d in irkDevices)
            cfg.Irks.Add(new KnownIrk { Id = d.Identifier["irk:".Length..], Irk = ByteString.CopyFrom(d.Irk) });
        foreach (var p in settings.IgnorePrefixes.Take(8)) cfg.IgnorePrefixes.Add(Truncate(p, 15));
        return cfg;
    }

    /// <summary>Cuts a string to at most max UTF-8 bytes without splitting a character (nanopb limits are bytes).</summary>
    public static string Truncate(string s, int max)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(s) <= max) return s;
        var end = s.Length;
        while (end > 0 && System.Text.Encoding.UTF8.GetByteCount(s.AsSpan(0, end)) > max) end--;
        if (end > 0 && char.IsHighSurrogate(s[end - 1])) end--;
        return s[..end];
    }
}
