// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BleLoc.Protocol;
using BleLoc.Server.Data;
using BleLoc.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BleLoc.Tests;

/// <summary>POST /api/v1/nodes/{id}/adopt (docs/api.md). Own server, so the added nodes do not affect other tests.</summary>
[Collection("server")]
public class AdoptApiTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    [Fact]
    public async Task Adopt_creates_a_new_node()
    {
        var response = await server.Http.PostAsJsonAsync("/api/v1/nodes/AA:BB:CC:00:00:01/adopt", new { name = "Flur" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("aabbcc000001", body.GetProperty("id").GetString());
        Assert.Matches("^[0-9a-f]{64}$", body.GetProperty("key").GetString()!);
        Assert.True(body.GetProperty("created").GetBoolean());
        Assert.Equal(server.Udp.BoundPort, body.GetProperty("udp_port").GetInt32());

        var node = await FindNode("aabbcc000001");
        Assert.Equal("Flur", node.Name);
        Assert.Equal(body.GetProperty("key").GetString(), Hex.Lower(node.Key));
        Assert.True(node.BeaconMinor > 0);
        Assert.Equal("Flur", server.App.Services.GetRequiredService<LiveState>().NodeNames["aabbcc000001"]);
    }

    [Fact]
    public async Task Adopt_rotates_the_key_of_an_existing_node()
    {
        var first = await Adopt("aabbcc000002", new StringContent(""));
        var second = await Adopt("aabbcc000002", JsonContent.Create(new { name = "" }));
        Assert.True(first.GetProperty("created").GetBoolean());
        Assert.False(second.GetProperty("created").GetBoolean());
        Assert.NotEqual(first.GetProperty("key").GetString(), second.GetProperty("key").GetString());

        var node = await FindNode("aabbcc000002");
        Assert.Equal("", node.Name);
        Assert.Equal(second.GetProperty("key").GetString(), Hex.Lower(node.Key));

        await Adopt("aabbcc000002", JsonContent.Create(new { name = "Bad" }));
        Assert.Equal("Bad", (await FindNode("aabbcc000002")).Name);
    }

    [Fact]
    public async Task Adopt_keeps_the_key_of_a_connected_node()
    {
        var first = await Adopt("aabbcc000003", new StringContent(""));
        var runtime = server.App.Services.GetRequiredService<BleLoc.Server.Transport.NodeRuntime>();
        runtime.Get("aabbcc000003").Online = true;
        try
        {
            var response = await server.Http.PostAsync("/api/v1/nodes/aabbcc000003/adopt", new StringContent(""));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(first.GetProperty("key").GetString(), Hex.Lower((await FindNode("aabbcc000003")).Key));
        }
        finally
        {
            runtime.Get("aabbcc000003").Online = false;
        }
    }

    [Fact]
    public async Task Identify_reports_an_offline_node()
    {
        var response = await server.Http.PostAsync("/api/v1/nodes/aabbcc0000ff/identify", new StringContent(""));
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.False(string.IsNullOrEmpty(body.GetProperty("error").GetString()));
    }

    [Theory]
    [InlineData("nothex000000")]
    [InlineData("aabbcc")]
    public async Task Adopt_rejects_an_invalid_id(string id)
    {
        var response = await server.Http.PostAsync($"/api/v1/nodes/{id}/adopt", new StringContent(""));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.False(string.IsNullOrEmpty(body.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task Adopt_requires_an_api_key()
    {
        using var anonymous = new HttpClient { BaseAddress = server.Http.BaseAddress };
        var response = await anonymous.PostAsync("/api/v1/nodes/aabbcc000003/adopt", new StringContent(""));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var scope = server.App.Services.CreateScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().Nodes.AnyAsync(n => n.Id == "aabbcc000003"));
    }

    private async Task<JsonElement> Adopt(string id, HttpContent content)
    {
        var response = await server.Http.PostAsync($"/api/v1/nodes/{id}/adopt", content);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    private async Task<Node> FindNode(string id)
    {
        using var scope = server.App.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Nodes.AsNoTracking().SingleAsync(n => n.Id == id);
    }
}
