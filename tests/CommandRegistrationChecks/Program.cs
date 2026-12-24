using NuttyBot;

var queue = new CommandRegistrationQueue();
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var lastStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var calls = new List<ulong>();
int syncs = 0;

async Task Global(CancellationToken ct)
{
    if (++syncs == 1)
    {
        started.SetResult();
        await release.Task.WaitAsync(ct);
        throw new InvalidOperationException("Simulated global registration failure");
    }
}

async Task Guild(ulong id, CancellationToken ct)
{
    calls.Add(id);
    if (id == 3) joined.SetResult();
    if (id == 1 && syncs == 1) throw new InvalidOperationException("Simulated guild registration failure");
    if (id == 4)
    {
        lastStarted.SetResult();
        await Task.Delay(Timeout.Infinite, ct);
    }
}

var output = Console.Out;
using var log = new StringWriter();
Console.SetOut(log);
try
{
    var worker = queue.RunAsync(() => [1, 2], Global, Guild, stop.Token);
    Require(queue.OnReadyAsync().IsCompletedSuccessfully, "Ready waits for registration");
    await started.Task.WaitAsync(stop.Token);
    Require(queue.OnJoinedGuildAsync(3).IsCompletedSuccessfully, "JoinedGuild waits for registration");
    Require(queue.OnReadyAsync().IsCompletedSuccessfully, "Reconnect waits for registration");
    Require(calls.Count == 0, "Registration overlapped the slow global request");
    release.SetResult();
    await joined.Task.WaitAsync(stop.Token);
    await queue.OnJoinedGuildAsync(4);
    await lastStarted.Task.WaitAsync(stop.Token);
    await stop.CancelAsync();
    await worker.WaitAsync(TimeSpan.FromSeconds(2));
    Require(syncs == 2 && calls.Count == 6 && calls.Count(id => id == 2) == 2 &&
        calls.Count(id => id == 3) == 1, "Missing or duplicate registrations");
    Require(log.ToString().Contains("ready to receive messages") && log.ToString().Contains("2 error(s)") &&
        log.ToString().Contains("completed successfully"),
        "Startup and registration errors must be distinguishable");
}
finally
{
    Console.SetOut(output);
    await stop.CancelAsync();
}
Console.WriteLine("PASS: Ready, join, reconnect, isolated errors, completion logging and cancellation. No Discord connection.");

static void Require(bool ok, string message)
{
    if (!ok) throw new Exception(message);
}
