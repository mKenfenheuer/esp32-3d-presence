// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace BleLoc.Tests;

/// <summary>Endpoints the Home Assistant panel uses: site geometry, node placement, discovered nodes.</summary>
[Collection("server")]
public class SiteApiTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    [Fact]
    public async Task Site_lists_floors_rooms_and_nodes()
    {
        var site = JsonDocument.Parse(await server.Http.GetStringAsync("/api/v1/site")).RootElement;
        var floor = site.GetProperty("floors").EnumerateArray().First();
        Assert.True(floor.GetProperty("width").GetDouble() > 0);
        Assert.NotEmpty(floor.GetProperty("rooms").EnumerateArray());
        Assert.NotEmpty(site.GetProperty("nodes").EnumerateArray());
    }

    [Fact]
    public async Task Node_position_can_be_set_changed_and_removed()
    {
        var site = JsonDocument.Parse(await server.Http.GetStringAsync("/api/v1/site")).RootElement;
        var floorId = site.GetProperty("floors")[0].GetProperty("id").GetString();
        var nodeId = site.GetProperty("nodes")[0].GetProperty("id").GetString();

        var put = await server.Http.PutAsync($"/api/v1/nodes/{nodeId}/position", Body($"{{\"floor_id\":\"{floorId}\",\"x\":2.345,\"y\":1.5,\"z\":2.2}}"));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var node = await Node(nodeId!);
        Assert.Equal(2.35, node.GetProperty("x").GetDouble(), 2);
        Assert.Equal(2.2, node.GetProperty("z").GetDouble(), 2);

        put = await server.Http.PutAsync($"/api/v1/nodes/{nodeId}/position", Body("{\"floor_id\":null}"));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await Node(nodeId!)).GetProperty("floor_id").ValueKind);

        put = await server.Http.PutAsync($"/api/v1/nodes/{nodeId}/position", Body($"{{\"floor_id\":\"{floorId}\"}}"));
        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
    }

    [Fact]
    public async Task Discovered_list_and_adopt_errors()
    {
        var list = JsonDocument.Parse(await server.Http.GetStringAsync("/api/v1/discovered")).RootElement;
        Assert.Equal(JsonValueKind.Array, list.ValueKind);
        var adopt = await server.Http.PostAsync("/api/v1/discovered/adopt", Body($"{{\"host\":\"127.0.0.1\",\"port\":{ServerFixture.FreeTcpPort()}}}"));
        Assert.Equal(HttpStatusCode.Conflict, adopt.StatusCode);
        Assert.Contains("antwortet nicht", await adopt.Content.ReadAsStringAsync());
    }

    private async Task<JsonElement> Node(string id)
    {
        var site = JsonDocument.Parse(await server.Http.GetStringAsync("/api/v1/site")).RootElement;
        return site.GetProperty("nodes").EnumerateArray().First(n => n.GetProperty("id").GetString() == id);
    }
}
