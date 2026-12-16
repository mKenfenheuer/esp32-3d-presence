// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;

namespace BleLoc.Server.Infrastructure;

/// <summary>Maps /data/options.json of the Home Assistant app to configuration keys.</summary>
public static class HomeAssistantOptions
{
    public static IConfigurationBuilder AddHomeAssistantOptions(this IConfigurationBuilder builder, string path = "/data/options.json")
    {
        if (!File.Exists(path)) return builder;

        var values = new Dictionary<string, string?>
        {
            ["BleLoc:DataDir"] = "/data",
        };
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            var value = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText();
            switch (p.Name)
            {
                case "log_level":
                    values["Logging:LogLevel:Default"] = value?.ToLowerInvariant() switch
                    {
                        "trace" => "Trace",
                        "debug" => "Debug",
                        "warning" => "Warning",
                        "error" => "Error",
                        _ => "Information",
                    };
                    break;
                case "http_port": values["BleLoc:HttpPort"] = value; break;
                case "udp_port": values["BleLoc:UdpPort"] = value; break;
                case "history_retention_days": values["BleLoc:HistoryRetentionDays"] = value; break;
                case "server_name": values["BleLoc:ServerName"] = value; break;
            }
        }
        return builder.AddInMemoryCollection(values);
    }
}
