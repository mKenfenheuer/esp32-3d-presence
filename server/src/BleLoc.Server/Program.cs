// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Text.Json;
using BleLoc.Server.Api;
using BleLoc.Server.Data;
using BleLoc.Server.Engine;
using BleLoc.Server.Hubs;
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Services;
using BleLoc.Server.Transport;
using BleLoc.Simulation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BleLoc.Server;

public partial class Program
{
    public static async Task Main(string[] args)
    {
        var app = Build(args);
        await InitialiseAsync(app);
        await app.RunAsync();
    }

    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Configuration.AddHomeAssistantOptions();
        builder.Configuration.AddEnvironmentVariables();
        configure?.Invoke(builder);

        var options = builder.Configuration.GetSection(BleLocOptions.Section).Get<BleLocOptions>() ?? new BleLocOptions();
        builder.Services.Configure<BleLocOptions>(builder.Configuration.GetSection(BleLocOptions.Section));
        Directory.CreateDirectory(options.DataDir);
        Directory.CreateDirectory(Path.Combine(options.DataDir, "plans"));

        if (string.IsNullOrEmpty(builder.Configuration["urls"]) && string.IsNullOrEmpty(builder.Configuration["ASPNETCORE_URLS"]))
            builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Any, options.HttpPort));

        builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={Path.Combine(options.DataDir, "bleloc.db")};Cache=Shared", s => s.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)));
        builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(options.DataDir, "keys")));

        builder.Services.AddIdentity<IdentityUser, IdentityRole>(o =>
            {
                o.Password.RequiredLength = 8;
                o.Password.RequireNonAlphanumeric = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireDigit = false;
                o.Lockout.MaxFailedAccessAttempts = 10;
            })
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders();
        builder.Services.ConfigureApplicationCookie(o =>
        {
            o.LoginPath = "/Account/Login";
            o.LogoutPath = "/Account/Logout";
            o.AccessDeniedPath = "/Account/Login";
            o.ExpireTimeSpan = TimeSpan.FromDays(30);
            o.SlidingExpiration = true;
            o.Cookie.Name = "bleloc.auth";
        });

        builder.Services.AddAuthentication(o =>
            {
                // AddIdentity sets the cookie as DefaultAuthenticateScheme, which wins over
                // DefaultScheme: without this line ingress requests never authenticate.
                o.DefaultScheme = AuthSchemes.Smart;
                o.DefaultAuthenticateScheme = AuthSchemes.Smart;
                o.DefaultChallengeScheme = AuthSchemes.Smart;
            })
            .AddPolicyScheme(AuthSchemes.Smart, "Cookie, ingress or API key", o =>
            {
                o.ForwardDefaultSelector = ctx =>
                {
                    if (ctx.Request.Path.StartsWithSegments("/api")) return AuthSchemes.ApiKey;
                    var opts = ctx.RequestServices.GetRequiredService<IOptions<BleLocOptions>>().Value;
                    if (IngressAuthenticationHandler.IsIngressRequest(ctx, opts)) return AuthSchemes.Ingress;
                    return AuthSchemes.Cookie;
                };
            })
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(AuthSchemes.ApiKey, null)
            .AddScheme<AuthenticationSchemeOptions, IngressAuthenticationHandler>(AuthSchemes.Ingress, null);

        builder.Services.AddAuthorization();
        builder.Services.AddControllersWithViews(o => o.Filters.Add(new AuthorizeFilter()));
        builder.Services.AddSignalR().AddJsonProtocol(o =>
        {
            o.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            o.PayloadSerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower;
        });
        builder.Services.AddHttpClient();
        // Request bodies of /api/v1 use snake_case like the responses (LiveState.Json).
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower;
            o.SerializerOptions.PropertyNameCaseInsensitive = true;
        });

        builder.Services.AddSingleton<EngineClock>();
        builder.Services.AddSingleton<SettingsService>();
        builder.Services.AddSingleton<SiteModelProvider>();
        builder.Services.AddSingleton<NodeRuntime>();
        builder.Services.AddSingleton<MeasurementQueue>();
        builder.Services.AddSingleton<NodeConfigBuilder>();
        builder.Services.AddSingleton<EnrollmentService>();
        builder.Services.AddSingleton<HaRegistry>();
        builder.Services.AddSingleton<DeviceSetupService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<DeviceSetupService>());
        builder.Services.AddSingleton<LiveState>();
        builder.Services.AddSingleton<NodeDiscovery>();
        builder.Services.AddScoped<NodeAdoptionService>();
        builder.Services.AddSingleton<NodeUpdateService>();
        builder.Services.AddSingleton<ApiKeyService>();
        builder.Services.AddSingleton<FirmwareService>();
        builder.Services.AddSingleton<CalibrationService>();
        builder.Services.AddScoped<NodeProvisioningService>();
        builder.Services.AddSingleton<IMeasurementObserver>(sp => sp.GetRequiredService<CalibrationService>());
        builder.Services.AddSingleton<TrackerService>();
        builder.Services.AddSingleton<TwinService>();
        builder.Services.AddSingleton<IMeasurementObserver>(sp => sp.GetRequiredService<TrackerService>());
        AddHosted<NodePlacementService>(builder.Services);
        builder.Services.AddSingleton<IMeasurementObserver>(sp => sp.GetRequiredService<NodePlacementService>());
        AddHosted<DbWorkQueue>(builder.Services);
        AddHosted<UdpTransport>(builder.Services);
        AddHosted<LocalizationService>(builder.Services);
        AddHosted<HistoryService>(builder.Services);
        AddHosted<LiveBroadcaster>(builder.Services);
        builder.Services.AddHostedService<NightlyCalibration>();
        builder.Services.AddHostedService<MdnsService>();
        builder.Services.AddHostedService<SupervisorService>();
        AddHosted<SimulationRunner>(builder.Services);

        var app = builder.Build();

        app.UseMiddleware<IngressPathBaseMiddleware>();
        app.UseForwardedHeaders();
        if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/Home/Error");
        app.UseStaticFiles();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseMiddleware<SetupRedirectMiddleware>();

        app.MapBleLocApi();
        app.MapHub<LiveHub>("/hubs/live");
        // Nodes download updates here; the log line shows whether a node got as far as the download.
        static IResult Firmware(string file, string? path, HttpContext http, ILogger<FirmwareService> log)
        {
            log.LogInformation("Firmware {File} requested by {Remote}: {Result}", file, http.Connection.RemoteIpAddress, path is null ? "not found" : "sent");
            return path is null ? Results.NotFound() : Results.File(path, "application/octet-stream");
        }
        app.MapGet("/firmware/{file}", (string file, FirmwareService fw, HttpContext http, ILogger<FirmwareService> log) =>
            Firmware(file, fw.PathFor(file), http, log)).AllowAnonymous();
        app.MapGet("/firmware/bundled/{file}", (string file, FirmwareService fw, HttpContext http, ILogger<FirmwareService> log) =>
            Firmware(file, fw.BundledPathFor(file), http, log)).AllowAnonymous();
        app.MapGet("/healthz", () => Results.Ok("ok")).AllowAnonymous();
        app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
        return app;
    }

    private static void AddHosted<T>(IServiceCollection services) where T : class, IHostedService
    {
        services.AddSingleton<T>();
        services.AddHostedService(sp => sp.GetRequiredService<T>());
    }

    /// <summary>Migrates the database, imports the seed scenario and builds the site model.</summary>
    public static async Task InitialiseAsync(WebApplication app)
    {
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.MigrateAsync();
            var options = scope.ServiceProvider.GetRequiredService<IOptions<BleLocOptions>>().Value;
            if (options.BootstrapApiKey is { Length: >= 20 } bootstrap && bootstrap.StartsWith(ApiKeyService.KeyPrefix, StringComparison.Ordinal))
            {
                var hash = ApiKeyService.Hash(bootstrap);
                if (!await db.ApiKeys.AnyAsync(k => k.Hash == hash))
                {
                    db.ApiKeys.Add(new ApiKey { Name = "Bootstrap", Hash = hash, Prefix = bootstrap[..8] });
                    await db.SaveChangesAsync();
                }
            }

            var seed = options.SeedScenario ?? (options.Simulation.Enabled ? options.Simulation.Scenario : null);
            if (!string.IsNullOrEmpty(seed) && File.Exists(seed))
            {
                if (await ScenarioImporter.ImportIfEmptyAsync(db, Scenario.Load(seed)))
                    app.Logger.LogInformation("Imported scenario {Scenario}", seed);
            }

            // Placed nodes take their names from the site model; the others need this list,
            // or they show their id after a restart until someone renames them.
            var live = app.Services.GetRequiredService<LiveState>();
            foreach (var n in await db.Nodes.AsNoTracking().Select(n => new { n.Id, n.Name }).ToListAsync())
                live.NodeNames[n.Id] = string.IsNullOrEmpty(n.Name) ? n.Id : n.Name;
        }

        await app.Services.GetRequiredService<SettingsService>().LoadAsync();
        await app.Services.GetRequiredService<FirmwareService>().RefreshAsync();
        await app.Services.GetRequiredService<SiteModelProvider>().RebuildAsync();
        await SetupRedirectMiddleware.RefreshAsync(app.Services);
    }
}

/// <summary>Sends every browser request to the first-run setup page until an administrator exists.</summary>
public sealed class SetupRedirectMiddleware(RequestDelegate next)
{
    private static volatile bool _hasUsers;

    public static async Task RefreshAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        _hasUsers = await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().Users.AnyAsync();
    }

    public static void MarkHasUsers() => _hasUsers = true;

    public Task InvokeAsync(HttpContext context)
    {
        if (_hasUsers || context.User.Identity?.AuthenticationType == AuthSchemes.Ingress) return next(context);
        var path = context.Request.Path;
        if (path.StartsWithSegments("/Account/Setup") || path.StartsWithSegments("/api") || path.StartsWithSegments("/css")
            || path.StartsWithSegments("/js") || path.StartsWithSegments("/firmware") || path.StartsWithSegments("/healthz"))
            return next(context);
        context.Response.Redirect(context.Request.PathBase + "/Account/Setup");
        return Task.CompletedTask;
    }
}
