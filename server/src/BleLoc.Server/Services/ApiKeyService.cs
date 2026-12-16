// SPDX-License-Identifier: Apache-2.0
using System.Security.Cryptography;
using System.Text;
using BleLoc.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Services;

/// <summary>API keys for Home Assistant and other clients. Only the SHA-256 hash is stored.</summary>
public sealed class ApiKeyService(IServiceScopeFactory scopes)
{
    public const string KeyPrefix = "blk_";

    public async Task<(ApiKey Entity, string Plain)> CreateAsync(string name, CancellationToken ct = default)
    {
        var plain = KeyPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var entity = new ApiKey { Name = name, Hash = Hash(plain), Prefix = plain[..8] };
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.ApiKeys.Add(entity);
        await db.SaveChangesAsync(ct);
        return (entity, plain);
    }

    public async Task<ApiKey?> ValidateAsync(string? plain, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(plain) || !plain.StartsWith(KeyPrefix, StringComparison.Ordinal)) return null;
        var hash = Hash(plain);
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Hash == hash && !k.Revoked, ct);
        if (key is null) return null;
        if (key.LastUsed is null || DateTime.UtcNow - key.LastUsed > TimeSpan.FromMinutes(5))
        {
            key.LastUsed = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        return key;
    }

    public async Task RevokeAsync(int id, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.ApiKeys.Where(k => k.Id == id).ExecuteUpdateAsync(s => s.SetProperty(k => k.Revoked, true), ct);
    }

    public static byte[] Hash(string plain) => SHA256.HashData(Encoding.UTF8.GetBytes(plain));
}
