// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using BleLoc.Protocol;
using BleLoc.Server.Transport;

namespace BleLoc.Server.Services;

/// <summary>Result of an adoption from the web UI: the node id on success, otherwise a message for the user.</summary>
public sealed record AdoptionResult(string? NodeId, string? Error)
{
    public bool Ok => Error is null;
}

/// <summary>
/// Adopts an unadopted node over its local HTTP API, as the Home Assistant integration does:
/// read the id from GET /api/status, create the node (or a new key), then POST key and
/// server address to /api/adopt. Nobody has to copy the 64-character key by hand.
/// </summary>
public sealed class NodeAdoptionService(
    NodeProvisioningService provisioning, NodeRuntime runtime, UdpTransport udp, NodeDiscovery discovery,
    IHttpClientFactory http, ILogger<NodeAdoptionService> log)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    public async Task<AdoptionResult> AdoptAsync(string host, int port, string? name, string? adminPassword, CancellationToken ct)
    {
        host = host.Trim();
        if (host.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) host = host[7..];
        host = host.TrimEnd('/');
        if (host.Length == 0 || host.Contains('/')) return new(null, "Bitte die IP-Adresse oder den Hostnamen des Knotens angeben, z. B. 192.168.1.50.");
        if (port is < 1 or > 65535) port = 80;
        if (name is { Length: > 32 }) return new(null, "Der Name hat höchstens 32 Zeichen.");
        if (!string.IsNullOrEmpty(adminPassword) && adminPassword.Length is < 8 or > 63)
            return new(null, "Das Admin-Passwort des Knotens braucht 8 bis 63 Zeichen.");

        using var client = http.CreateClient();
        client.Timeout = Timeout;
        var baseUri = new UriBuilder("http", host, port).Uri;

        // 1. Which node answers at this address?
        NodeId nodeId;
        try
        {
            using var response = await client.GetAsync(new Uri(baseUri, "/api/status"), ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                return new(null, "Der Knoten verlangt eine Anmeldung (Firmware vor 0.2.2 mit Admin-Passwort). Den Knoten zurücksetzen oder in Home Assistant übernehmen.");
            response.EnsureSuccessStatusCode();
            using var status = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = status.RootElement;
            if (!root.TryGetProperty("node_id", out var idProp) || !NodeId.TryParse(idProp.GetString(), out nodeId))
                return new(null, $"Unter {host} antwortet kein BLE-Loc-Knoten.");
            if (root.TryGetProperty("has_key", out var hasKey) && hasKey.GetBoolean())
                return new(null, "Der Knoten hat bereits einen Schlüssel. Zum erneuten Einrichten den Knoten zurücksetzen (Webseite des Knotens oder BOOT-Taste beim Einstecken 5 s halten).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            log.LogInformation(ex, "Node at {Host}:{Port} did not answer", host, port);
            return new(null, $"Der Knoten unter {host} antwortet nicht. Ist er im selben Netz wie der Server?");
        }

        var id = nodeId.ToString();
        // A connected node holds the current key; a new one would lock it out at its next restart.
        if (runtime.Nodes.TryGetValue(id, out var running) && running.Online)
            return new(null, "Der Knoten ist bereits mit diesem Server verbunden.");

        // 2. Address of this server as the node sees it: the local end of a route towards the node.
        string serverHost;
        try
        {
            var target = (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct)).First();
            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            probe.Connect(new IPEndPoint(target, port));
            serverHost = ((IPEndPoint)probe.LocalEndPoint!).Address.ToString();
        }
        catch (Exception ex) when (ex is SocketException or InvalidOperationException)
        {
            return new(null, $"Keine Route zum Knoten unter {host}: {ex.Message}");
        }

        // 3. Key on the server, then the same key on the node.
        var (node, _) = await provisioning.AdoptAsync(nodeId, name, ct);
        var form = new Dictionary<string, string>
        {
            ["key"] = Hex.Lower(node.Key),
            ["server_host"] = serverHost,
            ["server_port"] = udp.BoundPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (!string.IsNullOrWhiteSpace(name)) form["name"] = name.Trim();
        if (!string.IsNullOrEmpty(adminPassword))
        {
            // Sets the password on a node without one; a node with one checks it (firmware 0.2.2+).
            form["admin"] = adminPassword;
            form["current_admin"] = adminPassword;
        }
        try
        {
            using var response = await client.PostAsync(new Uri(baseUri, "/api/adopt"), new FormUrlEncodedContent(form), ct);
            if (!response.IsSuccessStatusCode)
            {
                var error = "";
                try { error = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("error").GetString() ?? ""; }
                catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { }
                return new(null, response.StatusCode switch
                {
                    HttpStatusCode.Forbidden => "Der Knoten ist bereits übernommen. Zum erneuten Einrichten den Knoten zurücksetzen.",
                    HttpStatusCode.Unauthorized => "Am Knoten ist ein Admin-Passwort gesetzt (Hotspot-Seite). Bitte dieses Passwort im Feld Admin-Passwort eintragen.",
                    _ => $"Der Knoten lehnt die Übernahme ab: {error}".TrimEnd(' ', ':'),
                });
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new(null, $"Der Knoten unter {host} hat die Übernahme nicht bestätigt: {ex.Message}");
        }

        discovery.Forget(id);
        log.LogInformation("Node {Id} at {Host} adopted from the web UI, server {Server}:{Port}", id, host, serverHost, udp.BoundPort);
        return new(id, null);
    }
}
