// SPDX-License-Identifier: Apache-2.0
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using BleLoc.Server.Data;
using BleLoc.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BleLoc.Server.Services;

/// <summary>A firmware image a node can update to. <see cref="Path"/> is the URL path below the server root.</summary>
public sealed record FirmwareOffer(string Version, string? Board, string Path, byte[] Sha256, long Size, bool Bundled);

/// <summary>
/// Stores uploaded firmware images under data/firmware and knows the images that ship with the
/// server (one per board, built by CI, see firmware/tools/bundle.py). Serves both to the nodes for OTA.
/// </summary>
public sealed partial class FirmwareService(IOptions<BleLocOptions> options, IServiceScopeFactory scopes, ILogger<FirmwareService> log)
{
    private IReadOnlyList<FirmwareOffer>? _bundled;

    /// <summary>Folder with manifest.json and one .bin per board.</summary>
    public string BundledDirectory => options.Value.BundledFirmwareDir ?? System.IO.Path.Combine(AppContext.BaseDirectory, "firmware");

    public IReadOnlyList<FirmwareOffer> Bundled => _bundled ??= LoadBundled();

    private List<FirmwareOffer> LoadBundled()
    {
        var manifest = System.IO.Path.Combine(BundledDirectory, "manifest.json");
        if (!File.Exists(manifest)) return [];
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
            var version = doc.RootElement.GetProperty("version").GetString() ?? "";
            var offers = new List<FirmwareOffer>();
            foreach (var image in doc.RootElement.GetProperty("images").EnumerateArray())
            {
                var file = image.GetProperty("file").GetString() ?? "";
                if (BundledPathFor(file) is null) continue;
                offers.Add(new FirmwareOffer(version, image.GetProperty("board").GetString(), "firmware/bundled/" + file,
                    Convert.FromHexString(image.GetProperty("sha256").GetString() ?? ""), image.GetProperty("size").GetInt64(), true));
            }
            log.LogInformation("Bundled firmware {Version} for {Boards}", version, string.Join(", ", offers.Select(o => o.Board)));
            return offers;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            log.LogWarning(ex, "Unreadable firmware manifest {Path}", manifest);
            return [];
        }
    }

    public string? BundledPathFor(string fileName)
    {
        if (fileName.Contains("..") || fileName.Contains('/') || fileName.Contains('\\')) return null;
        var path = System.IO.Path.Combine(BundledDirectory, fileName);
        return File.Exists(path) ? path : null;
    }

    private volatile IReadOnlyList<FirmwareOffer> _uploaded = [];

    /// <summary>Reloads the uploaded images; called at startup and after uploads and deletions.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _uploaded = (await db.Firmware.AsNoTracking().ToListAsync(ct))
            .Select(f => new FirmwareOffer(f.Version, f.Board, "firmware/" + f.FileName, f.Sha256, f.Size, false)).ToList();
    }

    /// <summary>Newest image for a board: bundled or uploaded, whichever has the higher version.</summary>
    public FirmwareOffer? Latest(string? board)
        => string.IsNullOrEmpty(board) ? null : Bundled.Concat(_uploaded).Where(o => o.Board == board)
            .OrderByDescending(o => o.Version, FirmwareVersion.Comparer).ThenBy(o => o.Bundled).FirstOrDefault();

    public Task<FirmwareOffer?> LatestForAsync(string? board, CancellationToken ct) => Task.FromResult(Latest(board));

    /// <summary>The newest image for the board, if it is newer than the running version.</summary>
    public FirmwareOffer? UpdateFor(string? board, string? running)
    {
        var latest = Latest(board);
        return latest is not null && !string.IsNullOrEmpty(running) && FirmwareVersion.Compare(latest.Version, running) > 0 ? latest : null;
    }
    public string Directory => Path.Combine(options.Value.DataDir, "firmware");

    public async Task<FirmwareImage> SaveAsync(Stream content, string originalName, string version, string? board, CancellationToken ct)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var safe = SafeName().Replace(Path.GetFileNameWithoutExtension(originalName), "_");
        var fileName = $"{safe}-{DateTime.UtcNow:yyyyMMddHHmmss}.bin";
        var path = Path.Combine(Directory, fileName);
        await using (var file = File.Create(path)) await content.CopyToAsync(file, ct);
        byte[] hash;
        await using (var file = File.OpenRead(path)) hash = await SHA256.HashDataAsync(file, ct);

        var image = new FirmwareImage { FileName = fileName, Version = version, Board = board, Sha256 = hash, Size = new FileInfo(path).Length };
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Firmware.Add(image);
        await db.SaveChangesAsync(ct);
        await RefreshAsync(ct);
        return image;
    }

    public string? PathFor(string fileName)
    {
        if (fileName.Contains("..") || fileName.Contains('/') || fileName.Contains('\\')) return null;
        var path = Path.Combine(Directory, fileName);
        return File.Exists(path) ? path : null;
    }

    [GeneratedRegex("[^A-Za-z0-9._-]")]
    private static partial Regex SafeName();
}

/// <summary>Orders firmware versions such as 0.2.1, 0.2.10 and 0.3.0-dev (pre-releases before the release).</summary>
public static class FirmwareVersion
{
    public static readonly IComparer<string?> Comparer = Comparer<string?>.Create(Compare);

    public static int Compare(string? a, string? b)
    {
        var (na, pa) = Parse(a);
        var (nb, pb) = Parse(b);
        for (var i = 0; i < Math.Max(na.Length, nb.Length); i++)
        {
            var c = (i < na.Length ? na[i] : 0).CompareTo(i < nb.Length ? nb[i] : 0);
            if (c != 0) return c;
        }
        if (pa == pb) return 0;
        if (pa.Length == 0) return 1;
        if (pb.Length == 0) return -1;
        return string.CompareOrdinal(pa, pb);
    }

    private static (int[] Numbers, string Pre) Parse(string? v)
    {
        v = (v ?? "").Trim().TrimStart('v', 'V');
        var dash = v.IndexOfAny(['-', '+']);
        var pre = dash >= 0 ? v[(dash + 1)..] : "";
        var core = dash >= 0 ? v[..dash] : v;
        var numbers = core.Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        return (numbers, pre);
    }
}
