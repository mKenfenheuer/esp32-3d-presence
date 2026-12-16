// SPDX-License-Identifier: Apache-2.0
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BleLoc.Server.Data;
using BleLoc.Server.Infrastructure;
using Microsoft.Extensions.Options;

namespace BleLoc.Server.Services;

/// <summary>Stores firmware images under data/firmware and serves them to the nodes for OTA.</summary>
public sealed partial class FirmwareService(IOptions<BleLocOptions> options, IServiceScopeFactory scopes)
{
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
