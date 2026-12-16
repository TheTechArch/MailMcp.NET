using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace MailMcp.Tests;

/// <param name="Data">The bytes after DATA, with the doubled dots undone.</param>
public sealed record SubmittedMail(string From, IReadOnlyList<string> To, byte[] Data);

/// <summary>A small SMTP server on loopback with real TLS, which records what it gets and can be told to misbehave.</summary>
public sealed class FakeSmtpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();

    public ConcurrentQueue<string> Commands { get; } = [];
    public ConcurrentQueue<SubmittedMail> Accepted { get; } = [];
    public string User { get; set; } = "kari";
    public string Password { get; set; } = "secret-marker-password";
    public string Capabilities { get; set; } = "8BITMIME SMTPUTF8 PIPELINING CHUNKING";
    public bool Plaintext { get; set; }

    /// <summary>Refuses this recipient.</summary>
    public string? RefuseRecipient { get; set; }

    /// <summary>The answer to the command, such as <c>MAIL</c>, instead of the normal one.</summary>
    public Dictionary<string, string> Answers { get; } = [];

    /// <summary>The answer after the message, instead of the normal one.</summary>
    public string? AnswerAfterData { get; set; }

    /// <summary>Takes the message and drops the connection without an answer.</summary>
    public bool LoseAnswer { get; set; }

    /// <summary>Answers this way of signing in, such as PLAIN, with 534 for too weak.</summary>
    public string? RefuseMethod { get; set; }

    /// <summary>Drops the connection after the first line of the message.</summary>
    public bool DropDuringData { get; set; }

    /// <summary>Drops the connection when this command arrives.</summary>
    public string? DropOn { get; set; }

    /// <summary>Runs when a command arrives, before it is answered.</summary>
    public Action<string>? OnCommand { get; set; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public FakeSmtpServer()
    {
        _listener.Start();
        _ = AcceptAsync();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        try
                        {
                            await ServeAsync(client);
                        }
                        catch
                        {
                            // The tests see the effect on the program, not here.
                        }
                    }
                });
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        Stream stream = client.GetStream();
        if (!Plaintext)
        {
            var tls = new SslStream(stream);
            await tls.AuthenticateAsServerAsync(FakeImapServer.CreateCertificate());
            stream = tls;
        }

        var buffered = new BufferedStream(stream, 64 * 1024);
        async Task Send(string text)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(text + "\r\n"));
        }

        async Task<byte[]?> ReadLine()
        {
            using var line = new MemoryStream();
            var one = new byte[1];
            while (await buffered.ReadAsync(one, _stop.Token) == 1)
            {
                line.Write(one);
                if (one[0] == '\n')
                {
                    return line.ToArray();
                }
            }

            return null;
        }

        await Send("220 fake ready");
        string from = "";
        List<string> to = [];
        while (await ReadLine() is { } raw)
        {
            var line = Encoding.Latin1.GetString(raw).TrimEnd('\r', '\n');
            var verb = line.Split(' ', ':')[0].ToUpperInvariant();
            Commands.Enqueue(verb == "AUTH" ? "AUTH" : line);
            OnCommand?.Invoke(verb);
            if (DropOn == verb)
            {
                return;
            }

            if (Answers.TryGetValue(verb, out var other))
            {
                await Send(other);
                continue;
            }

            switch (verb)
            {
                case "EHLO":
                    var all = new[] { "fake", "AUTH PLAIN LOGIN" }.Concat(Capabilities.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(c => c.Replace('_', ' '))).ToList();
                    await Send(string.Join("\r\n", all.Select((c, i) => $"250{(i == all.Count - 1 ? ' ' : '-')}{c}")));
                    break;
                case "AUTH" when RefuseMethod is { } refused && line.Contains(refused, StringComparison.Ordinal):
                    await Send("534 server-text-marker");
                    break;
                case "AUTH" when line == "AUTH LOGIN":
                    await Send("334 VXNlcm5hbWU6");
                    var name = await ReadLine();
                    await Send("334 UGFzc3dvcmQ6");
                    var secret = await ReadLine();
                    await Send(Decode(name) == User && Decode(secret) == Password ? "235 ok" : "535 server-text-marker");
                    break;
                case "AUTH":
                    var given = line.Split(' ') is [_, "PLAIN", var initial] ? initial : null;
                    if (given is null)
                    {
                        await Send("334 ");
                        given = Encoding.ASCII.GetString((await ReadLine())!).Trim();
                    }

                    await Send(Encoding.UTF8.GetString(Convert.FromBase64String(given)) == $"\0{User}\0{Password}" ? "235 ok" : "535 server-text-marker");
                    break;
                case "MAIL":
                    from = Address(line);
                    to = [];
                    await Send("250 ok");
                    break;
                case "RCPT":
                    if (Address(line) == RefuseRecipient)
                    {
                        await Send("550 server-text-marker");
                        break;
                    }

                    to.Add(Address(line));
                    await Send("250 ok");
                    break;
                case "DATA":
                    await Send("354 go on");
                    using (var data = new MemoryStream())
                    {
                        // Without the dot at the end there is no message, as in a real server.
                        while (true)
                        {
                            if (await ReadLine() is not { } next || DropDuringData)
                            {
                                return;
                            }

                            if (next.AsSpan().SequenceEqual(".\r\n"u8))
                            {
                                break;
                            }

                            data.Write(next[0] == '.' ? next.AsSpan(1) : next);
                        }

                        if (AnswerAfterData is { } refusal)
                        {
                            await Send(refusal);
                            break;
                        }

                        Accepted.Enqueue(new(from, to, data.ToArray()));
                    }

                    if (LoseAnswer)
                    {
                        return;
                    }

                    await Send("250 taken");
                    break;
                case "QUIT":
                    await Send("221 bye");
                    return;
                default:
                    await Send("250 ok");
                    break;
            }
        }
    }

    private static string Decode(byte[]? line) => Encoding.UTF8.GetString(Convert.FromBase64String(Encoding.ASCII.GetString(line!).Trim()));

    private static string Address(string line) => line[(line.IndexOf('<') + 1)..line.IndexOf('>')];

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        _stop.Dispose();
    }
}
