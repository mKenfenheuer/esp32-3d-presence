// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace BleLoc.Server.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<IdentityUser>(options)
{
    public DbSet<Floor> Floors => Set<Floor>();
    public DbSet<Room> Rooms => Set<Room>();
    public DbSet<Wall> Walls => Set<Wall>();
    public DbSet<Zone> Zones => Set<Zone>();
    public DbSet<Node> Nodes => Set<Node>();
    public DbSet<TrackedDevice> Devices => Set<TrackedDevice>();
    public DbSet<FingerprintSample> Fingerprints => Set<FingerprintSample>();
    public DbSet<CheckPoint> CheckPoints => Set<CheckPoint>();
    public DbSet<ValidationResult> ValidationResults => Set<ValidationResult>();
    public DbSet<RoomStay> RoomStays => Set<RoomStay>();
    public DbSet<PositionSample> PositionSamples => Set<PositionSample>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<FirmwareImage> Firmware => Set<FirmwareImage>();
    public DbSet<Setting> Settings => Set<Setting>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        var polygonConverter = new ValueConverter<List<Point2>, string>(
            v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
            v => JsonSerializer.Deserialize<List<Point2>>(v, JsonSerializerOptions.Default) ?? new List<Point2>());
        var polygonComparer = new ValueComparer<List<Point2>>(
            (a, c) => a!.SequenceEqual(c!),
            v => v.Aggregate(0, (h, p) => HashCode.Combine(h, p.GetHashCode())),
            v => v.ToList());

        b.Entity<Room>().Property(r => r.Polygon).HasConversion(polygonConverter, polygonComparer);
        b.Entity<Zone>().Property(z => z.Polygon).HasConversion(polygonConverter, polygonComparer);
        b.Entity<Floor>().HasMany(f => f.Rooms).WithOne(r => r.Floor!).HasForeignKey(r => r.FloorId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Floor>().HasMany(f => f.Walls).WithOne(w => w.Floor!).HasForeignKey(w => w.FloorId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Floor>().HasMany(f => f.Zones).WithOne(z => z.Floor!).HasForeignKey(z => z.FloorId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<TrackedDevice>().HasIndex(d => d.Identifier).IsUnique();
        b.Entity<RoomStay>().HasIndex(s => new { s.DeviceId, s.From });
        b.Entity<PositionSample>().HasIndex(s => new { s.DeviceId, s.Time });
        b.Entity<FingerprintSample>().HasIndex(s => s.FloorId);
        b.Entity<ApiKey>().HasIndex(k => k.Hash).IsUnique();
    }
}
