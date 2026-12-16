// SPDX-License-Identifier: Apache-2.0
namespace BleLoc.Server.Infrastructure;

public sealed class BleLocOptions
{
    public const string Section = "BleLoc";

    /// <summary>Directory for the SQLite database, plan images and firmware files.</summary>
    public string DataDir { get; set; } = "data";
    public int HttpPort { get; set; } = 8080;
    public int UdpPort { get; set; } = 47900;
    public string ServerName { get; set; } = "BLE-Loc";
    public int HistoryRetentionDays { get; set; } = 30;
    /// <summary>Scenario JSON imported into an empty database (demo and tests).</summary>
    public string? SeedScenario { get; set; }
    public bool MdnsEnabled { get; set; } = true;
    /// <summary>Address of the Home Assistant ingress proxy. Requests from it with X-Ingress-Path are trusted.</summary>
    public string IngressProxy { get; set; } = "172.30.32.2";
    /// <summary>Folder with the firmware images shipped with the server; default: firmware/ next to the binaries.</summary>
    public string? BundledFirmwareDir { get; set; }
    public SimulationOptions Simulation { get; set; } = new();
    /// <summary>
    /// Optional API key (blk_...) created at start if missing, for automated setups such as
    /// CI or the demo compose file. Leave empty in production and create keys in the UI.
    /// </summary>
    public string? BootstrapApiKey { get; set; }
    /// <summary>Set by the Home Assistant app (SUPERVISOR_TOKEN present).</summary>
    public bool SupervisorDiscovery { get; set; } = true;
}

public sealed class SimulationOptions
{
    /// <summary>Runs virtual nodes against the own UDP port, for demos and UI tests.</summary>
    public bool Enabled { get; set; }
    public string? Scenario { get; set; }
}
