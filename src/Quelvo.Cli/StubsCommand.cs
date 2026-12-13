using System.CommandLine;
using Quelvo.Replay;

namespace Quelvo.Cli;

/// <summary>
/// <c>quelvo stubs</c> (ADR 0054): runs the side-effect stubs of a stubs file on their own until stopped, printing each
/// call as it arrives. It is for recording a legacy app where the services it calls do not exist: the app gets the same
/// answers while it is recorded as it will get while it is replayed.
/// </summary>
public static class StubsCommand
{
    /// <summary>The line printed once every stub listens, for a script to wait on.</summary>
    public const string ReadyLine = "Stubs ready.";

    public static Command Build(TextWriter output, TextWriter error)
    {
        var file = new Argument<string>("stubs") { Description = "The stubs file, as given to quelvo replay --stubs." };
        var command = new Command("stubs", "Run the side-effect stubs of a stubs file until stopped (Ctrl+C), printing each call.");
        command.Arguments.Add(file);
        command.SetAction((parseResult, cancellationToken) => RunAsync(parseResult.GetValue(file)!, output, error, cancellationToken));
        return command;
    }

    public static async Task<int> RunAsync(string path, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        StubProfile profile;
        try
        {
            profile = StubProfile.Load(path);
        }
        catch (InvalidDataException ex)
        {
            error.WriteLine(ex.Message);
            return 1;
        }

        List<ISideEffectStub> stubs = [];
        if (profile.Http is { } http)
        {
            stubs.Add(new HttpStubServer(http));
        }

        if (profile.Smtp is { } smtp)
        {
            stubs.Add(new SmtpStubServer(smtp));
        }

        var log = new SideEffectLog();
        var started = new List<ISideEffectStub>();
        try
        {
            foreach (var stub in stubs)
            {
                try
                {
                    await stub.StartAsync(log, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or InvalidOperationException)
                {
                    error.WriteLine($"The {stub.Name} stub could not listen on {stub.Address}: {ex.Message}");
                    return 1;
                }

                started.Add(stub);
                output.WriteLine($"{stub.Name} stub listening at {stub.Address}");
            }

            output.WriteLine(ReadyLine);
            output.Flush();

            var printed = 0;
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Stopped: the loop ends, and what is left is printed below.
                }

                printed = Print(log.Calls, printed, output);
            }

            // A stop can come between a print and the loop's check, not only during the wait: print what is left.
            Print(log.Calls, printed, output);
        }
        finally
        {
            foreach (var stub in started)
            {
                await stub.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        var calls = log.Calls;
        var unmatched = calls.Count(c => c.Unmatched);
        output.WriteLine($"Stopped after {calls.Count} call(s), {unmatched} unanswered.");
        return 0;
    }

    private static int Print(IReadOnlyList<SideEffectCall> calls, int printed, TextWriter output)
    {
        for (var i = printed; i < calls.Count; i++)
        {
            var call = calls[i];
            output.WriteLine($"{(call.Unmatched ? "UNANSWERED " : "")}{call.Stub} {call.Description}");
        }

        if (calls.Count > printed)
        {
            output.Flush();
        }

        return calls.Count;
    }
}
