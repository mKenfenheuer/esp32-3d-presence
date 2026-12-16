// SPDX-License-Identifier: Apache-2.0
using System.Threading.Channels;
using BleLoc.Server.Data;

namespace BleLoc.Server.Services;

/// <summary>Serialises small database writes from hot paths (UDP, engine) onto one background worker.</summary>
public sealed class DbWorkQueue(IServiceScopeFactory scopes, ILogger<DbWorkQueue> log) : BackgroundService
{
    private readonly Channel<Func<AppDbContext, Task>> _queue = Channel.CreateBounded<Func<AppDbContext, Task>>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public void Enqueue(Func<AppDbContext, Task> work) => _queue.Writer.TryWrite(work);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var work in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await work(db);
                // Drain what is already queued in the same context to save round trips.
                var n = 0;
                while (n++ < 200 && _queue.Reader.TryRead(out var more)) await more(db);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Database work item failed");
            }
        }
    }
}
