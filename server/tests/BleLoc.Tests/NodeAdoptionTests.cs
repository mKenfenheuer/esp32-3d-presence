// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Text;
using BleLoc.Protocol;
using BleLoc.Server.Data;
using BleLoc.Server.Services;
using Makaretu.Dns;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BleLoc.Tests;

/// <summary>Adoption from the web UI over the node's HTTP API, and the mDNS discovery behind it.</summary>
[Collection("server")]
public class NodeAdoptionTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    /// <summary>Minimal node web server: GET /api/status and POST /api/adopt.</summary>
    private sealed class FakeNode : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _loop;
        public int Port { get; }
        public string Id { get; init; } = "aabbcc0000a1";
        public bool HasKey { get; set; }
        public int AdoptStatus { get; set; } = 200;
        public Dictionary<string, string>? Adopted { get; private set; }

        public FakeNode()
        {
            Port = ServerFixture.FreeTcpPort();
            _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            _listener.Start();
            _loop = Task.Run(LoopAsync);
        }

        private async Task LoopAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); } catch { return; }
                var body = "";
                if (ctx.Request.Url!.AbsolutePath == "/api/status")
                    body = $"{{\"node_id\":\"{Id}\",\"has_key\":{(HasKey ? "true" : "false")},\"admin_set\":false}}";
                else if (ctx.Request.Url.AbsolutePath == "/api/adopt" && ctx.Request.HttpMethod == "POST")
                {
                    using var reader = new StreamReader(ctx.Request.InputStream);
                    Adopted = (await reader.ReadToEndAsync()).Split('&').Select(p => p.Split('=', 2))
                        .ToDictionary(p => WebUtility.UrlDecode(p[0]), p => WebUtility.UrlDecode(p[1]));
                    ctx.Response.StatusCode = AdoptStatus;
                    body = AdoptStatus == 200 ? "{\"ok\":true}" : "{\"ok\":false,\"error\":\"refused\"}";
                }
                else ctx.Response.StatusCode = 404;
                var bytes = Encoding.UTF8.GetBytes(body);
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            await _loop;
        }
    }

    private async Task<AdoptionResult> Adopt(FakeNode node, string? name = null, string? admin = null)
    {
        using var scope = server.App.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<NodeAdoptionService>().AdoptAsync("127.0.0.1", node.Port, name, admin, CancellationToken.None);
    }

    [Fact]
    public async Task Adoption_sends_the_new_key_to_the_node()
    {
        await using var node = new FakeNode { Id = "aabbcc0000a1" };
        var result = await Adopt(node, "Küche", "geheim123");

        Assert.True(result.Ok, result.Error);
        Assert.Equal("aabbcc0000a1", result.NodeId);
        Assert.NotNull(node.Adopted);
        using var scope = server.App.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Nodes.AsNoTracking().FirstAsync(n => n.Id == "aabbcc0000a1");
        Assert.Equal(Hex.Lower(stored.Key), node.Adopted!["key"]);
        Assert.Equal("Küche", stored.Name);
        Assert.Equal("127.0.0.1", node.Adopted["server_host"]);
        Assert.Equal(server.Udp.BoundPort.ToString(), node.Adopted["server_port"]);
        Assert.Equal("Küche", node.Adopted["name"]);
        Assert.Equal("geheim123", node.Adopted["admin"]);
        Assert.Equal("geheim123", node.Adopted["current_admin"]);
    }

    [Fact]
    public async Task Node_with_a_key_is_not_touched()
    {
        await using var node = new FakeNode { Id = "aabbcc0000a2", HasKey = true };
        var result = await Adopt(node);
        Assert.False(result.Ok);
        Assert.Contains("zurücksetzen", result.Error);
        Assert.Null(node.Adopted);
    }

    [Fact]
    public async Task Refusal_of_the_node_is_reported()
    {
        await using var node = new FakeNode { Id = "aabbcc0000a3", AdoptStatus = 403 };
        var result = await Adopt(node);
        Assert.False(result.Ok);
        Assert.Contains("bereits übernommen", result.Error);
    }

    [Fact]
    public async Task Node_with_an_admin_password_asks_for_it()
    {
        await using var node = new FakeNode { Id = "aabbcc0000a4", AdoptStatus = 401 };
        var result = await Adopt(node);
        Assert.False(result.Ok);
        Assert.Contains("Admin-Passwort", result.Error);
    }

    [Fact]
    public async Task Unreachable_address_is_reported()
    {
        using var scope = server.App.Services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<NodeAdoptionService>()
            .AdoptAsync("127.0.0.1", ServerFixture.FreeTcpPort(), null, null, CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Contains("antwortet nicht", result.Error);
    }

    [Fact]
    public void Discovery_reads_unadopted_nodes_from_mdns_answers()
    {
        var discovery = new NodeDiscovery();
        var msg = new Message { QR = true };
        var instance = new DomainName("bleloc-a1b2c3._bleloc-node._tcp.local");
        msg.Answers.Add(new PTRRecord { Name = new DomainName("_bleloc-node._tcp.local"), DomainName = instance });
        msg.AdditionalRecords.Add(new SRVRecord { Name = instance, Target = new DomainName("bleloc-a1b2c3.local"), Port = 80 });
        msg.AdditionalRecords.Add(new TXTRecord { Name = instance, Strings = ["id=DCDA0C57926C", "adopted=0", "board=xiao-esp32s3", "fw=0.2.1", "name="] });
        msg.AdditionalRecords.Add(new ARecord { Name = new DomainName("bleloc-a1b2c3.local"), Address = IPAddress.Parse("10.0.0.7") });

        discovery.Observe(msg, new IPEndPoint(IPAddress.Parse("10.0.0.99"), 5353));

        var node = Assert.Single(discovery.Unadopted());
        Assert.Equal("dcda0c57926c", node.Id);
        Assert.Equal(IPAddress.Parse("10.0.0.7"), node.Address);
        Assert.Equal("xiao-esp32s3", node.Board);

        // The same node after its adoption drops out of the list.
        var txt = msg.AdditionalRecords.OfType<TXTRecord>().Single();
        txt.Strings = ["id=dcda0c57926c", "adopted=1"];
        discovery.Observe(msg, null);
        Assert.Empty(discovery.Unadopted());
    }
}
