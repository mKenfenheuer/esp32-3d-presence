// SPDX-License-Identifier: Apache-2.0
using BleLoc.Protocol.V1;
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Transport;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;

namespace BleLoc.Server.Services;

/// <summary>Outcome of an update request; <see cref="Status"/> doubles as the HTTP status of the API.</summary>
public sealed record UpdateResult(int Status, string? Version, string? Error)
{
    public bool Ok => Error is null;
}

/// <summary>
/// Starts firmware updates over the air: the node downloads the image from this server
/// (HTTP, checked against the SHA-256 in the command) and restarts into it. A node that does
/// not come up with the new image rolls back by itself.
/// </summary>
public sealed class NodeUpdateService(NodeRuntime runtime, UdpTransport udp, FirmwareService firmware, IServer server, IOptions<BleLocOptions> options)
{
    /// <summary>Updates a node to the newest image for its board, or to the given image.</summary>
    public async Task<UpdateResult> StartAsync(string nodeId, FirmwareOffer? image, CancellationToken ct)
    {
        if (!runtime.Nodes.TryGetValue(nodeId, out var status) || !status.Online)
            return new(504, null, "Der Knoten ist offline.");
        image ??= await firmware.LatestForAsync(status.Board, ct);
        if (image is null) return new(404, null, $"Für die Platine {status.Board ?? "(unbekannt)"} liegt keine Firmware vor.");
        if (FirmwareVersion.Compare(image.Version, status.Firmware) == 0 && image.Bundled)
            return new(409, image.Version, $"Der Knoten hat Firmware {image.Version} bereits.");
        if (status.LocalAddress is null)
            return new(409, null, "Die Server-Adresse aus Sicht des Knotens ist noch unbekannt. Bitte in einer Minute erneut versuchen.");

        var cmd = new Command
        {
            Action = Command.Types.Action.OtaUpdate,
            Url = $"http://{status.LocalAddress}:{HttpPort()}/{image.Path}",
            Sha256 = Google.Protobuf.ByteString.CopyFrom(image.Sha256),
        };
        var ack = await udp.SendCommandAsync(nodeId, cmd, ct);
        if (ack is null) return new(504, image.Version, "Der Knoten hat nicht geantwortet.");
        if (ack.Result != Ack.Types.Result.Ok)
            return new(409, image.Version, ack.Result == Ack.Types.Result.Busy ? "Der Knoten installiert gerade ein Update." : $"Der Knoten meldet: {ack.Result} {ack.Message}".TrimEnd());
        return new(202, image.Version, null);
    }

    /// <summary>Port of the web server as the nodes reach it (the first bound address).</summary>
    private int HttpPort()
    {
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        var first = addresses?.Select(a => new Uri(a.Replace("+", "localhost").Replace("*", "localhost").Replace("[::]", "localhost"))).FirstOrDefault();
        return first?.Port ?? options.Value.HttpPort;
    }
}
