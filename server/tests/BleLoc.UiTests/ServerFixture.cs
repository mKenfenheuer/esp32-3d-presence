// SPDX-License-Identifier: Apache-2.0
using System.Net;
using BleLoc.Server;
using BleLoc.Server.Services;
using BleLoc.Server.Transport;
using BleLoc.Simulation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace BleLoc.UiTests;

/// <summary>
/// Starts the real server in-process with a temporary data directory, free ports and the
/// demo-house simulation, creates the administrator and launches Chromium.
/// </summary>
public sealed class ServerFixture : IAsyncLifetime
{
    public const string AdminUser = "admin";
    public const string AdminPassword = "Test-Passwort-1";

    private WebApplication? _app;
    private IPlaywright? _playwright;

    public string DataDir { get; } = Path.Combine(Path.GetTempPath(), "bleloc-ui-" + Guid.NewGuid().ToString("N")[..8]);
    public string BaseUrl { get; private set; } = "";
    public IBrowser Browser { get; private set; } = null!;
    public IServiceProvider Services => _app!.Services;
    public SimulatorHost Simulator => Services.GetRequiredService<SimulationRunner>().Host!;
    public SimulationWorld World => Simulator.World;
    public LiveState Live => Services.GetRequiredService<LiveState>();
    public int UdpPort => Services.GetRequiredService<UdpTransport>().BoundPort;
    public IPEndPoint UdpEndpoint => new(IPAddress.Loopback, UdpPort);

    public static string RepoServerDir
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "BleLoc.sln"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("server directory not found");
        }
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(DataDir);

        // Demo house, but with the AirTag unregistered so the Find My enrolment can be tested.
        var scenario = Scenario.Load(Path.Combine(RepoServerDir, "scenarios", "demo-house.json"));
        scenario.Devices.First(d => d.Type == "findmy").Register = false;
        var scenarioPath = Path.Combine(DataDir, "scenario.json");
        await File.WriteAllTextAsync(scenarioPath, scenario.ToJson());

        var contentRoot = Path.Combine(RepoServerDir, "src", "BleLoc.Server");
        _app = BleLoc.Server.Program.Build(["--contentRoot", contentRoot, "--applicationName", "BleLoc.Server", "--environment", "Development"], b =>
        {
            b.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["urls"] = "http://127.0.0.1:0",
                ["BleLoc:DataDir"] = DataDir,
                ["BleLoc:UdpPort"] = "0",
                ["BleLoc:MdnsEnabled"] = "false",
                // IngressTests play the Supervisor proxy from 127.0.0.1.
                ["BleLoc:IngressProxy"] = "127.0.0.1",
                ["BleLoc:SupervisorDiscovery"] = "false",
                ["BleLoc:Simulation:Enabled"] = "true",
                ["BleLoc:Simulation:Scenario"] = scenarioPath,
                ["Logging:LogLevel:Default"] = "Warning",
            });
        });
        await BleLoc.Server.Program.InitialiseAsync(_app);
        await _app.StartAsync();
        BaseUrl = _app.Urls.First().TrimEnd('/');

        using (var scope = _app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var result = await users.CreateAsync(new IdentityUser(AdminUser), AdminPassword);
            if (!result.Succeeded) throw new InvalidOperationException(string.Join(", ", result.Errors.Select(e => e.Description)));
        }
        SetupRedirectMiddleware.MarkHasUsers();

        var exit = Microsoft.Playwright.Program.Main(["install", "chromium"]);
        if (exit != 0) throw new InvalidOperationException($"Playwright install failed with {exit}");
        _playwright = await Playwright.CreateAsync();
        Browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
    }

    public async Task<IPage> NewPageAsync(bool mobile = false, bool login = true)
    {
        var context = await Browser.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = BaseUrl,
            ViewportSize = mobile ? new ViewportSize { Width = 390, Height = 844 } : new ViewportSize { Width = 1440, Height = 900 },
            IsMobile = mobile,
            HasTouch = mobile,
            Locale = "de-DE",
        });
        context.SetDefaultTimeout(20_000);
        var page = await context.NewPageAsync();
        page.Dialog += async (_, d) => await d.AcceptAsync();
        if (login) await LoginAsync(page);
        return page;
    }

    public static async Task LoginAsync(IPage page)
    {
        await page.GotoAsync("/Account/Login");
        await page.FillAsync("#UserName", AdminUser);
        await page.FillAsync("#Password", AdminPassword);
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync(u => !u.Contains("/Account/Login"));
    }

    /// <summary>Clicks a point given in floor plan metres on an SVG map.</summary>
    public static async Task ClickMapAsync(IPage page, string mapTestId, double x, double y)
    {
        var map = page.Locator($"[data-testid={mapTestId}]");
        await map.ScrollIntoViewIfNeededAsync();
        var p = await map.EvaluateAsync<double[]>(@"(svg, xy) => {
            const pt = svg.createSVGPoint(); pt.x = xy[0]; pt.y = xy[1];
            const r = pt.matrixTransform(svg.getScreenCTM());
            return [r.x, r.y];
        }", new[] { x, y });
        await page.Mouse.ClickAsync((float)p[0], (float)p[1]);
    }

    public async Task DisposeAsync()
    {
        if (Browser is not null) await Browser.DisposeAsync();
        _playwright?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
        try { Directory.Delete(DataDir, true); } catch (IOException) { }
    }
}

[CollectionDefinition("server")]
public sealed class ServerCollection : ICollectionFixture<ServerFixture>;
