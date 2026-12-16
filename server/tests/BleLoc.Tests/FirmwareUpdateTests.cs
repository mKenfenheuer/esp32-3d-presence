// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BleLoc.Tests;

/// <summary>Firmware shipped with the server and the OTA update of nodes (docs/api.md).</summary>
[Collection("server")]
public class FirmwareUpdateTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    [Theory]
    [InlineData("0.2.2", "0.2.1", 1)]
    [InlineData("0.2.10", "0.2.9", 1)]
    [InlineData("0.3.0", "0.2.99", 1)]
    [InlineData("0.2.1", "0.2.1", 0)]
    [InlineData("0.2.1", "0.2.1-dev", 1)]
    [InlineData("v0.2.1", "0.2.1", 0)]
    [InlineData("0.2", "0.2.0", 0)]
    [InlineData("0.1.0-sim", "0.2.0", -1)]
    public void Versions_compare_numerically(string a, string b, int expected)
        => Assert.Equal(expected, Math.Sign(FirmwareVersion.Compare(a, b)));

    [Fact]
    public async Task Bundled_image_is_offered_to_older_nodes_of_the_same_board()
    {
        var dir = Directory.CreateTempSubdirectory("bleloc-fw-").FullName;
        try
        {
            var bin = new byte[] { 0xE9, 1, 2, 3 };
            await File.WriteAllBytesAsync(Path.Combine(dir, "seeed-xiao-esp32s3.bin"), bin);
            await File.WriteAllTextAsync(Path.Combine(dir, "manifest.json"), JsonSerializer.Serialize(new
            {
                version = "0.2.2",
                images = new[] { new { board = "seeed-xiao-esp32s3", env = "xiao-esp32s3", file = "seeed-xiao-esp32s3.bin", size = bin.Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(bin)) } },
            }));
            var service = new FirmwareService(Options.Create(new BleLocOptions { BundledFirmwareDir = dir }),
                server.App.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<FirmwareService>.Instance);
            await service.RefreshAsync();

            var offer = Assert.IsType<FirmwareOffer>(service.UpdateFor("seeed-xiao-esp32s3", "0.2.1"));
            Assert.Equal("0.2.2", offer.Version);
            Assert.Equal("firmware/bundled/seeed-xiao-esp32s3.bin", offer.Path);
            Assert.Equal(SHA256.HashData(bin), offer.Sha256);
            Assert.Null(service.UpdateFor("seeed-xiao-esp32s3", "0.2.2"));
            Assert.Null(service.UpdateFor("m5stack-nanoc6", "0.2.1"));
            Assert.Null(service.BundledPathFor("../manifest.json"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Update_of_an_unknown_node_reports_offline()
    {
        var response = await server.Http.PostAsync("/api/v1/nodes/aabbccddeeff/update", null);
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
    }

    [Fact]
    public async Task Node_list_carries_the_firmware_fields()
    {
        var nodes = JsonDocument.Parse(await server.Http.GetStringAsync("/api/v1/nodes")).RootElement;
        var first = nodes.EnumerateArray().First();
        Assert.True(first.TryGetProperty("board", out _));
        Assert.True(first.TryGetProperty("firmware_latest", out _));
        Assert.False(first.GetProperty("update_available").GetBoolean());
    }
}
