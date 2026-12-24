using System.Threading.Channels;

namespace NuttyBot;

internal sealed class CommandRegistrationQueue
{
    // A null ID requests a full sync after Ready. Never run the reader on the gateway callback.
    private readonly Channel<ulong?> _requests = Channel.CreateUnbounded<ulong?>(
        new UnboundedChannelOptions { SingleReader = true, AllowSynchronousContinuations = false });

    public Task OnReadyAsync() => Enqueue(null);
    public Task OnJoinedGuildAsync(ulong guildId) => Enqueue(guildId);

    private Task Enqueue(ulong? guildId)
    {
        _requests.Writer.TryWrite(guildId);
        return Task.CompletedTask;
    }

    public async Task RunAsync(Func<IEnumerable<ulong>> currentGuilds,
        Func<CancellationToken, Task> registerGlobal, Func<ulong, CancellationToken, Task> registerGuild,
        CancellationToken ct)
    {
        try
        {
            while (await _requests.Reader.WaitToReadAsync(ct))
            {
                bool fullSync = false;
                var guilds = new HashSet<ulong>();
                while (_requests.Reader.TryRead(out var id))
                {
                    if (id.HasValue) guilds.Add(id.Value);
                    else fullSync = true;
                }

                ct.ThrowIfCancellationRequested();
                int failures = 0;
                if (fullSync)
                {
                    guilds.UnionWith(currentGuilds());
                    Console.WriteLine($"Discord is ready to receive messages. Checking commands in {guilds.Count} server(s) in the background.");
                    try { await registerGlobal(ct); }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        failures++;
                        Console.WriteLine($"Failed to register global commands: {ex.Message}");
                    }
                }
                foreach (var id in guilds)
                {
                    ct.ThrowIfCancellationRequested();
                    try { await registerGuild(id, ct); }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        failures++;
                        Console.WriteLine($"Failed to register commands in guild {id}: {ex.Message}");
                    }
                }
                ct.ThrowIfCancellationRequested();
                Console.WriteLine(failures == 0
                    ? "Command registration completed successfully."
                    : $"Command registration finished with {failures} error(s). See the registration errors above.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { _requests.Writer.TryComplete(); }
    }
}
