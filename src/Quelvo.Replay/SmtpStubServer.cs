using System.Net;
using System.Net.Sockets;
using System.Text;
using MimeKit;

namespace Quelvo.Replay;

/// <summary>
/// An SMTP server that accepts every mail and delivers none (ADR 0053). Each mail is logged by what it says, not by its
/// bytes: the envelope, the From, To, Cc, Reply-To and Subject headers, the decoded text and HTML bodies, and the names
/// and types of attachments. Message-ID, Date, MIME boundaries and transfer encodings differ between .NET Framework's
/// <c>SmtpClient</c> and its replacements without meaning anything, so they are left out.
/// <para>
/// It offers no STARTTLS and no AUTH, so a client set to require either fails to send, which shows up as a difference.
/// </para>
/// </summary>
public sealed class SmtpStubServer(SmtpStubSettings settings) : ISideEffectStub
{
    private const int MaxLineBytes = 64 * 1024;
    private const int MaxMessageBytes = 10 * 1024 * 1024;

    private readonly List<TcpListener> listeners = [];
    private readonly List<Task> acceptLoops = [];
    private CancellationTokenSource? stopping;

    public string Name => "smtp";

    public string Address { get; private set; } = $"{settings.Host}:{settings.Port}";

    public Task StartAsync(SideEffectLog log, CancellationToken cancellationToken = default)
    {
        var address = settings.Host switch
        {
            "*" or "0.0.0.0" => IPAddress.Any,
            "localhost" => IPAddress.Loopback,
            _ when IPAddress.TryParse(settings.Host, out var parsed) => parsed,
            _ => throw new InvalidOperationException(
                $"The SMTP stub listens on localhost, * or an IP address, not {settings.Host}."),
        };

        var first = new TcpListener(address, settings.Port);
        first.Start();
        listeners.Add(first);
        var port = ((IPEndPoint)first.LocalEndpoint).Port;

        // "localhost" can resolve to ::1 first (.NET Framework's SmtpClient tries it), so listen there too when the
        // machine has IPv6.
        if (settings.Host == "localhost" && Socket.OSSupportsIPv6)
        {
            var ipv6 = new TcpListener(IPAddress.IPv6Loopback, port);
            try
            {
                ipv6.Start();
                listeners.Add(ipv6);
            }
            catch (SocketException)
            {
                // No IPv6 loopback after all: IPv4 is enough.
            }
        }

        Address = $"{settings.Host}:{port}";
        stopping = new CancellationTokenSource();
        foreach (var listener in listeners)
        {
            acceptLoops.Add(AcceptAsync(listener, log, stopping.Token));
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (stopping is null)
        {
            return;
        }

        await stopping.CancelAsync().ConfigureAwait(false);
        foreach (var listener in listeners)
        {
            listener.Stop();
        }

        try
        {
            await Task.WhenAll(acceptLoops).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped while waiting for a connection.
        }

        stopping.Dispose();
        stopping = null;
        listeners.Clear();
        acceptLoops.Clear();
    }

    private async Task AcceptAsync(TcpListener server, SideEffectLog log, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await server.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            _ = Task.Run(() => ServeAsync(client, log, cancellationToken), CancellationToken.None);
        }
    }

    private async Task ServeAsync(TcpClient client, SideEffectLog log, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                await new Session(client.GetStream(), log, Name).RunAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // The client went away, or the stub is stopping.
            }
        }
    }

    /// <summary>
    /// What one mail says, as text to compare (ADR 0053). Recipients are sorted; bodies have their line endings made
    /// <c>\n</c> and trailing whitespace removed.
    /// </summary>
    internal static (string Description, string Content) Describe(string? envelopeFrom, IReadOnlyList<string> envelopeTo, MimeMessage message)
    {
        var to = envelopeTo.Order(StringComparer.OrdinalIgnoreCase).ToList();
        var content = new StringBuilder();
        content.Append("envelope from: ").Append(envelopeFrom ?? "").Append('\n');
        content.Append("envelope to: ").AppendJoin(", ", to).Append('\n');
        Header(content, "From", message.From);
        Header(content, "To", message.To);
        Header(content, "Cc", message.Cc);
        Header(content, "Reply-To", message.ReplyTo);
        content.Append("Subject: ").Append(message.Subject ?? "").Append('\n');
        if (message.TextBody is { } text)
        {
            content.Append("\ntext:\n").Append(Tidy(text)).Append('\n');
        }

        if (message.HtmlBody is { } html)
        {
            content.Append("\nhtml:\n").Append(Tidy(html)).Append('\n');
        }

        foreach (var attachment in message.Attachments)
        {
            var name = attachment is MimePart part ? part.FileName : null;
            content.Append("\nattachment: ").Append(name ?? "(no name)").Append(" (").Append(attachment.ContentType.MimeType).Append(')');
        }

        var description = $"mail to {string.Join(", ", to)}: {message.Subject}";
        return (description, content.ToString().TrimEnd('\n'));
    }

    private static void Header(StringBuilder content, string name, InternetAddressList addresses)
    {
        if (addresses.Count > 0)
        {
            content.Append(name).Append(": ").AppendJoin(", ", addresses.Mailboxes.Select(m => m.Address).Order(StringComparer.OrdinalIgnoreCase)).Append('\n');
        }
    }

    private static string Tidy(string body) => string.Join('\n', body.ReplaceLineEndings("\n").Split('\n').Select(l => l.TrimEnd())).Trim('\n');

    /// <summary>One SMTP conversation: enough of RFC 5321 for an app's mail client to hand over its mails.</summary>
    private sealed class Session(NetworkStream stream, SideEffectLog log, string stubName)
    {
        private readonly byte[] buffer = new byte[8192];
        private int start;
        private int end;
        private string? from;
        private readonly List<string> to = [];

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            await ReplyAsync("220 quelvo-stub ESMTP", cancellationToken).ConfigureAwait(false);
            while (await ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } raw)
            {
                var line = Encoding.ASCII.GetString(raw);
                var verb = (line.Length >= 4 ? line[..4] : line).ToUpperInvariant();
                switch (verb)
                {
                    case "EHLO":
                        await ReplyAsync("250-quelvo-stub\r\n250-8BITMIME\r\n250 SMTPUTF8", cancellationToken).ConfigureAwait(false);
                        break;
                    case "HELO":
                        await ReplyAsync("250 quelvo-stub", cancellationToken).ConfigureAwait(false);
                        break;
                    case "MAIL":
                        from = Path(line);
                        to.Clear();
                        await ReplyAsync("250 OK", cancellationToken).ConfigureAwait(false);
                        break;
                    case "RCPT":
                        to.Add(Path(line) ?? "");
                        await ReplyAsync("250 OK", cancellationToken).ConfigureAwait(false);
                        break;
                    case "DATA":
                        await ReceiveAsync(cancellationToken).ConfigureAwait(false);
                        break;
                    case "RSET":
                        from = null;
                        to.Clear();
                        await ReplyAsync("250 OK", cancellationToken).ConfigureAwait(false);
                        break;
                    case "NOOP":
                        await ReplyAsync("250 OK", cancellationToken).ConfigureAwait(false);
                        break;
                    case "QUIT":
                        await ReplyAsync("221 Bye", cancellationToken).ConfigureAwait(false);
                        return;
                    default:
                        await ReplyAsync("502 Command not implemented", cancellationToken).ConfigureAwait(false);
                        break;
                }
            }
        }

        private async Task ReceiveAsync(CancellationToken cancellationToken)
        {
            if (to.Count == 0)
            {
                await ReplyAsync("503 RCPT first", cancellationToken).ConfigureAwait(false);
                return;
            }

            await ReplyAsync("354 End data with <CR><LF>.<CR><LF>", cancellationToken).ConfigureAwait(false);
            using var data = new MemoryStream();
            var tooLarge = false;
            while (await ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (line is [(byte)'.'])
                {
                    break;
                }

                // Dot-stuffing: a line the client started with a dot was sent with a second one.
                var offset = line is [(byte)'.', ..] ? 1 : 0;
                if (data.Length + line.Length < MaxMessageBytes)
                {
                    data.Write(line, offset, line.Length - offset);
                    data.Write("\r\n"u8);
                }
                else
                {
                    tooLarge = true;
                }
            }

            if (tooLarge)
            {
                log.Add(stubName, $"mail to {string.Join(", ", to)}: (over {MaxMessageBytes} bytes, not read)", null, compared: true, unmatched: false);
            }
            else
            {
                data.Position = 0;
                var message = await MimeMessage.LoadAsync(data, cancellationToken).ConfigureAwait(false);
                var (description, content) = Describe(from, to, message);
                log.Add(stubName, description, content, compared: true, unmatched: false);
            }

            from = null;
            to.Clear();
            await ReplyAsync("250 OK: delivered nowhere", cancellationToken).ConfigureAwait(false);
        }

        private static string? Path(string line)
        {
            var open = line.IndexOf('<', StringComparison.Ordinal);
            var close = line.IndexOf('>', open + 1);
            return open >= 0 && close > open ? line[(open + 1)..close] : null;
        }

        private async Task ReplyAsync(string reply, CancellationToken cancellationToken) =>
            await stream.WriteAsync(Encoding.ASCII.GetBytes(reply + "\r\n"), cancellationToken).ConfigureAwait(false);

        /// <summary>The next line without its CRLF (or bare LF), or null at the end of the stream.</summary>
        private async Task<byte[]?> ReadLineAsync(CancellationToken cancellationToken)
        {
            using var line = new MemoryStream();
            while (true)
            {
                if (start == end)
                {
                    start = 0;
                    end = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (end == 0)
                    {
                        return line.Length > 0 ? line.ToArray() : null;
                    }
                }

                var newline = Array.IndexOf(buffer, (byte)'\n', start, end - start);
                var stop = newline < 0 ? end : newline;
                if (line.Length < MaxLineBytes)
                {
                    line.Write(buffer, start, stop - start);
                }

                if (newline < 0)
                {
                    start = end;
                    continue;
                }

                start = newline + 1;
                var bytes = line.ToArray();
                return bytes is [.., (byte)'\r'] ? bytes[..^1] : bytes;
            }
        }
    }
}
