using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using MimeKit;

namespace MailMcp.Tests;

public sealed class FakeMessage
{
    public required uint Uid { get; init; }
    public required string Raw { get; init; }
    public DateTimeOffset Received { get; init; } = DateTimeOffset.Now;
    public HashSet<string> Flags { get; init; } = [];

    public MimeMessage Mime() => MimeMessage.Load(new MemoryStream(Encoding.Latin1.GetBytes(Raw)));
}

public sealed class FakeFolder(string attributes = "\\HasNoChildren")
{
    public string Attributes { get; } = attributes;
    public uint UidValidity { get; set; } = 1000;
    public List<FakeMessage> Messages { get; } = [];

    /// <summary>Marks that can be changed here. Null: the server does not say.</summary>
    public string? PermanentFlags { get; set; } = "\\Seen \\Flagged \\Deleted \\Answered \\Draft \\*";

    private uint _highest;

    /// <summary>A number is never used twice, not even after the message is gone.</summary>
    public uint NextUid => (_highest = Math.Max(_highest, Messages.Select(m => m.Uid).DefaultIfEmpty().Max())) + 1;

    public void Remove(FakeMessage message)
    {
        _ = NextUid;
        Messages.Remove(message);
    }
}

/// <summary>
/// A small IMAP server on loopback with real TLS. It knows only what the program uses, records every command, and can
/// be told to misbehave.
/// </summary>
public sealed class FakeImapServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly X509Certificate2 _certificate = CreateCertificate();
    private readonly ConcurrentBag<TcpClient> _clients = [];

    public Dictionary<string, FakeFolder> Folders { get; } = new() { ["INBOX"] = new FakeFolder() };
    public ConcurrentQueue<string> Commands { get; } = [];
    public string User { get; set; } = "kari";
    public string Password { get; set; } = "secret-marker-password";
    public int Connections;

    public bool Plaintext { get; set; }
    public string? HangOn { get; set; }
    public string? DropOnceOn { get; set; }
    public string? FloodOn { get; set; }

    /// <summary>Saves the message and then drops the connection, so that the answer is lost.</summary>
    public bool LoseAppendAnswer { get; set; }

    public bool RefuseAppend { get; set; }

    public bool UidPlus { get; set; } = true;
    public bool Move { get; set; }

    /// <summary>Carries out the command and then drops the connection.</summary>
    public string? LoseAnswerOn { get; set; }

    /// <summary>Answers NO and does nothing.</summary>
    public string? RefuseOn { get; set; }

    public bool SelectIsReadOnly { get; set; }

    /// <summary>Moves only the first of several messages and then refuses.</summary>
    public bool MoveStopsHalfway { get; set; }

    public char Separator { get; set; } = '/';

    /// <summary>Where the user's folders are, such as <c>INBOX.</c> with some servers.</summary>
    public string Prefix { get; set; } = "";

    /// <summary>Some servers do not say which number a copy got.</summary>
    public bool ReportCopiedUids { get; set; } = true;

    /// <summary>Names a message that was not asked for as the source of the first copy, like a faulty server.</summary>
    public bool NameWrongSource { get; set; }

    /// <summary>Says during COPY that it no longer offers UIDPLUS.</summary>
    public bool ForgetUidPlusOnCopy { get; set; }

    /// <summary>Messages removed for good by a command that clears out everything marked as deleted.</summary>
    public List<uint> ClearedOut { get; } = [];

    /// <summary>Claims this range of matches in a few bytes.</summary>
    public string? CompactSearchResult { get; set; }

    /// <summary>Delivers no content beyond this position, like a faulty server.</summary>
    public int? ContentEndsAt { get; set; }

    /// <summary>Sent before the answer to FETCH, as when another program changes a flag.</summary>
    public string? UnrelatedUpdate { get; set; }

    /// <summary>Runs when a command arrives, before it is answered.</summary>
    public Action<string>? OnCommand { get; set; }

    /// <summary>Puts file names in the structure as raw UTF-8.</summary>
    public bool Utf8Structure { get; set; }

    /// <summary>Sent instead of the real structure.</summary>
    public string? StructureOverride { get; set; }
    public bool ReportAppendedUid { get; set; } = true;

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public FakeImapServer()
    {
        _listener.Start();
        _ = AcceptAsync();
    }

    public void DropConnections()
    {
        foreach (var client in _clients)
        {
            client.Dispose();
        }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _clients.Add(client);
                Interlocked.Increment(ref Connections);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await ServeAsync(client);
                    }
                    catch
                    {
                        // The tests see the effect on the program, not here.
                    }
                    finally
                    {
                        client.Dispose();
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
            await tls.AuthenticateAsServerAsync(_certificate);
            stream = tls;
        }

        async Task Send(string text) => await stream.WriteAsync((Utf8Structure ? Encoding.UTF8 : Encoding.Latin1).GetBytes(text));

        var capabilities = (CompactSearchResult is null ? "" : "ESEARCH ") + "IMAP4rev1 LITERAL+ NAMESPACE SPECIAL-USE AUTH=PLAIN SASL-IR" + (UidPlus ? " UIDPLUS" : "") + (Move ? " MOVE" : "");
        await Send($"* OK [CAPABILITY {capabilities}] ready\r\n");
        FakeFolder? open = null;
        var writable = false;

        while (await ReadCommandAsync(stream, Send) is { } line)
        {
            var parts = line.Split(' ', 3);
            var (tag, verb, rest) = (parts[0], parts[1].ToUpperInvariant(), parts.Length > 2 ? parts[2] : "");
            if (verb == "UID")
            {
                var sub = rest.Split(' ', 2);
                (verb, rest) = ("UID " + sub[0].ToUpperInvariant(), sub.Length > 1 ? sub[1] : "");
            }

            Commands.Enqueue(verb is "AUTHENTICATE" or "LOGIN" or "APPEND" ? verb : $"{verb} {rest}".Trim());
            OnCommand?.Invoke(verb);
            if (HangOn == verb)
            {
                await Task.Delay(Timeout.Infinite, _stop.Token);
            }

            if (DropOnceOn == verb)
            {
                DropOnceOn = null;
                return;
            }

            if (FloodOn == verb)
            {
                await Send("* 1 FETCH (UID 1 BODY[] {1000000000}\r\n");
                var block = new string('x', 64 * 1024);
                while (true)
                {
                    await Send(block);
                }
            }

            if (RefuseOn == verb)
            {
                await Send($"{tag} NO server-text-marker\r\n");
                continue;
            }

            if (LoseAnswerOn == verb)
            {
                LoseAnswerOn = null;
                await ChangeAsync(tag, verb, rest, open!, _ => Task.CompletedTask);
                return;
            }

            if (verb is "UID STORE" or "UID COPY" or "UID MOVE" or "UID EXPUNGE" or "EXPUNGE" or "CREATE" or "SUBSCRIBE")
            {
                if (!writable && verb is "UID STORE" or "UID MOVE" or "UID EXPUNGE" or "EXPUNGE")
                {
                    await Send($"{tag} NO the folder is open for reading only\r\n");
                    continue;
                }

                await ChangeAsync(tag, verb, rest, open!, Send);
                continue;
            }

            switch (verb)
            {
                case "CAPABILITY":
                    await Send($"* CAPABILITY {capabilities}\r\n{tag} OK done\r\n");
                    break;
                case "AUTHENTICATE":
                    var given = Encoding.UTF8.GetString(Convert.FromBase64String(rest.Split(' ')[1]));
                    await Send(given == $"\0{User}\0{Password}" ? $"{tag} OK signed in\r\n" : $"{tag} NO [AUTHENTICATIONFAILED] server-text-marker\r\n");
                    break;
                case "NAMESPACE":
                    await Send($"* NAMESPACE ((\"{Prefix}\" \"{Separator}\")) NIL NIL\r\n{tag} OK done\r\n");
                    break;
                case "LIST":
                    await ListAsync(tag, rest, Send);
                    break;
                case "EXAMINE" or "SELECT":
                    writable = verb == "SELECT" && !SelectIsReadOnly;
                    var name = Decode(rest.Split(" (")[0].Trim('"'));
                    name = name.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? "INBOX" : name;
                    if (Folders.TryGetValue(name, out open))
                    {
                        var permanent = open.PermanentFlags is { } flags ? $"* OK [PERMANENTFLAGS ({(writable ? flags : "")})] ok\r\n" : "";
                        await Send($"* FLAGS (\\Seen \\Flagged \\Deleted \\Answered \\Draft)\r\n{permanent}* {open.Messages.Count} EXISTS\r\n* 0 RECENT\r\n* OK [UIDVALIDITY {open.UidValidity}] ok\r\n* OK [UIDNEXT {open.NextUid}] ok\r\n{tag} OK [{(writable ? "READ-WRITE" : "READ-ONLY")}] done\r\n");
                    }
                    else
                    {
                        await Send($"{tag} NO no such folder\r\n");
                    }

                    break;
                case "STATUS":
                    var asked = Decode(Words(rest)[0]);
                    asked = asked.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? "INBOX" : asked;
                    await Send(Folders.TryGetValue(asked, out var status) && !status.Attributes.Contains("\\Noselect")
                        ? $"* STATUS \"{Encode(asked)}\" (UIDVALIDITY {status.UidValidity})\r\n{tag} OK done\r\n"
                        : $"{tag} NO no such folder\r\n");
                    break;
                case "UID SEARCH":
                    if (CompactSearchResult is not null)
                    {
                        await Send($"* ESEARCH (TAG \"{tag}\") UID ALL {CompactSearchResult}\r\n{tag} OK done\r\n");
                        break;
                    }

                    var found = Search(open!, rest);
                    await Send($"* SEARCH{string.Concat(found.Select(u => " " + u))}\r\n{tag} OK done\r\n");
                    break;
                case "UID FETCH":
                    await Send(UnrelatedUpdate ?? "");
                    await FetchAsync(open!, rest, StructureOverride, ContentEndsAt, Send);
                    await Send($"{tag} OK done\r\n");
                    break;
                case "APPEND":
                    var first = rest.IndexOf(") \"", StringComparison.Ordinal);
                    var target = Folders[Decode(rest.Split(" (")[0].Trim('"'))];
                    if (RefuseAppend)
                    {
                        await Send($"{tag} NO server-text-marker\r\n");
                        break;
                    }

                    var uid = target.NextUid;
                    target.Messages.Add(new FakeMessage { Uid = uid, Raw = rest[(first + 3)..rest.LastIndexOf('"')], Flags = [.. rest[(rest.IndexOf('(') + 1)..first].Split(' ')] });
                    if (LoseAppendAnswer)
                    {
                        LoseAppendAnswer = false;
                        return;
                    }

                    await Send(ReportAppendedUid ? $"{tag} OK [APPENDUID {target.UidValidity} {uid}] done\r\n" : $"{tag} OK done\r\n");
                    break;
                case "UNSELECT" or "CLOSE":
                    if (verb == "CLOSE" && writable)
                    {
                        foreach (var message in open!.Messages.Where(m => m.Flags.Contains("\\Deleted")).ToList())
                        {
                            ClearedOut.Add(message.Uid);
                            open.Remove(message);
                        }
                    }

                    open = null;
                    await Send($"{tag} OK done\r\n");
                    break;
                case "LOGOUT":
                    await Send($"* BYE\r\n{tag} OK done\r\n");
                    return;
                case "NOOP":
                    await Send($"{tag} OK done\r\n");
                    break;
                default:
                    await Send($"{tag} BAD not supported by the test server\r\n");
                    break;
            }
        }
    }

    private async Task ChangeAsync(string tag, string verb, string rest, FakeFolder open, Func<string, Task> send)
    {
        if (verb == "CREATE")
        {
            var name = Decode(rest.Split(" (")[0].Trim('"'));
            await send(Folders.TryAdd(name, new FakeFolder()) ? $"{tag} OK done\r\n" : $"{tag} NO exists\r\n");
            return;
        }

        if (verb == "SUBSCRIBE")
        {
            await send($"{tag} OK done\r\n");
            return;
        }

        var words = rest.Split(' ', 3);
        var chosen = verb == "EXPUNGE" ? [.. open.Messages] : open.Messages.Where(m => InSet(m.Uid, words[0])).ToList();
        var removed = new StringBuilder();
        void Remove(FakeMessage message)
        {
            removed.Append($"* {open.Messages.IndexOf(message) + 1} EXPUNGE\r\n");
            open.Remove(message);
        }

        switch (verb)
        {
            case "UID STORE":
                foreach (var flag in words[2].Trim('(', ')').Split(' '))
                {
                    chosen.ForEach(m => _ = words[1].StartsWith('+') ? m.Flags.Add(flag) : m.Flags.Remove(flag));
                }

                await send($"{tag} OK done\r\n");
                break;
            case "UID COPY" or "UID MOVE":
                if (!Folders.TryGetValue(Decode(rest[(words[0].Length + 1)..].Trim('"')), out var target))
                {
                    await send($"{tag} NO [TRYCREATE] no such folder\r\n");
                    break;
                }

                var halfway = verb == "UID MOVE" && MoveStopsHalfway;
                chosen = halfway ? [.. chosen.Take(1)] : chosen;
                var next = target.NextUid;
                var map = chosen.Select((m, i) => (Old: m.Uid, New: next + (uint)i)).ToList();
                target.Messages.AddRange(chosen.Zip(map, (m, n) => new FakeMessage { Uid = n.New, Raw = m.Raw, Received = m.Received, Flags = [.. m.Flags] }));
                var sources = map.Select((m, i) => i == 0 && NameWrongSource ? m.Old + 100 : m.Old);
                var code = ReportCopiedUids && map.Count > 0 ? $"[COPYUID {target.UidValidity} {string.Join(',', sources)} {string.Join(',', map.Select(m => m.New))}] " : "";
                if (verb == "UID MOVE")
                {
                    chosen.ForEach(Remove);
                    if (halfway)
                    {
                        await send($"{removed}{tag} NO stopped\r\n");
                        break;
                    }

                    await send($"* OK {code}moved\r\n{removed}{tag} OK done\r\n");
                }
                else
                {
                    var forget = ForgetUidPlusOnCopy ? "* CAPABILITY IMAP4rev1 LITERAL+ NAMESPACE SPECIAL-USE AUTH=PLAIN SASL-IR\r\n" : "";
                    await send($"{forget}{tag} OK {code}done\r\n");
                }

                break;
            default:
                var marked = chosen.Where(m => m.Flags.Contains("\\Deleted")).ToList();
                if (verb == "EXPUNGE")
                {
                    ClearedOut.AddRange(marked.Select(m => m.Uid));
                }

                marked.ForEach(Remove);
                await send($"{removed}{tag} OK done\r\n");
                break;
        }
    }

    private async Task ListAsync(string tag, string rest, Func<string, Task> send)
    {
        var pattern = Decode(Words(rest.Split(" RETURN ")[0])[^1]);
        var match = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("%", $"[^{Regex.Escape(Separator.ToString())}]*") + "$";
        foreach (var (name, folder) in Folders)
        {
            if (Regex.IsMatch(name, match, name == "INBOX" ? RegexOptions.IgnoreCase : RegexOptions.None))
            {
                await send($"* LIST ({folder.Attributes}) \"{Separator}\" \"{Encode(name)}\"\r\n");
            }
        }

        await send($"{tag} OK done\r\n");
    }

    /// <summary>Folder names travel in their own encoding: &amp; starts a piece of changed Base64 (RFC 3501, 5.1.3).</summary>
    private static string Encode(string name) => Regex.Replace(name, "&|[^ -~]+", m => m.Value == "&" ? "&-"
        : "&" + Convert.ToBase64String(Encoding.BigEndianUnicode.GetBytes(m.Value)).TrimEnd('=').Replace('/', ',') + "-");

    private static string Decode(string name) => Regex.Replace(name, "&([^-]*)-", m => m.Groups[1].Length == 0 ? "&"
        : Encoding.BigEndianUnicode.GetString(Convert.FromBase64String(m.Groups[1].Value.Replace(',', '/').PadRight((m.Groups[1].Length + 3) / 4 * 4, '='))));

    /// <summary>Reads one command with its literals, which are put back as quoted strings.</summary>
    private static async Task<string?> ReadCommandAsync(Stream stream, Func<string, Task> send)
    {
        var command = new StringBuilder();
        while (true)
        {
            var line = new List<byte>();
            var one = new byte[1];
            do
            {
                if (await stream.ReadAsync(one) == 0)
                {
                    return null;
                }

                line.Add(one[0]);
            }
            while (one[0] != '\n');

            var text = Encoding.UTF8.GetString([.. line]).TrimEnd('\r', '\n');
            var open = text.EndsWith('}') ? text.LastIndexOf('{') : -1;
            if (open < 0)
            {
                return command.Append(text).ToString();
            }

            command.Append(text[..open]);
            var size = int.Parse(text[(open + 1)..^1].TrimEnd('+'), CultureInfo.InvariantCulture);
            if (!text.EndsWith("+}"))
            {
                await send("+ go on\r\n");
            }

            var literal = new byte[size];
            await stream.ReadExactlyAsync(literal);
            command.Append('"').Append(Encoding.UTF8.GetString(literal)).Append('"');
        }
    }

    private static List<uint> Search(FakeFolder folder, string criteria)
    {
        var words = Words(criteria);
        IEnumerable<FakeMessage> result = folder.Messages;
        for (var i = 0; i < words.Count; i++)
        {
            string Next() => words[++i];
            Func<FakeMessage, bool> test;
            switch (words[i].ToUpperInvariant())
            {
                case "RETURN": Next(); continue;
                case "CHARSET": Next(); continue;
                case "ALL": continue;
                case "UID": var set = Next(); test = m => InSet(m.Uid, set); break;
                case "NOT": var flag = Next(); test = m => !m.Flags.Contains("\\" + flag, StringComparer.OrdinalIgnoreCase); break;
                case "UNDELETED": test = m => !m.Flags.Contains("\\Deleted"); break;
                case "UNSEEN": test = m => !m.Flags.Contains("\\Seen"); break;
                case "SEEN": test = m => m.Flags.Contains("\\Seen"); break;
                case "FLAGGED": test = m => m.Flags.Contains("\\Flagged"); break;
                case "UNFLAGGED": test = m => !m.Flags.Contains("\\Flagged"); break;
                case "FROM": var from = Next(); test = m => Has(m.Mime().Headers["From"], from); break;
                case "TO": var to = Next(); test = m => Has(m.Mime().Headers["To"], to); break;
                case "SUBJECT": var subject = Next(); test = m => Has(m.Mime().Subject, subject); break;
                case "TEXT": var text = Next(); test = m => Has(m.Mime().ToString(), text) || Has(m.Mime().TextBody, text) || Has(m.Mime().Subject, text); break;
                case "HEADER": var header = Next(); var value = Next(); test = m => Has(m.Mime().Headers[header], value); break;
                case "SINCE": var since = Day(Next()); test = m => m.Received.Date >= since; break;
                case "BEFORE": var before = Day(Next()); test = m => m.Received.Date < before; break;
                default: throw new InvalidOperationException("Unknown search word " + words[i]);
            }

            result = result.Where(test).ToList();
        }

        return [.. result.Select(m => m.Uid)];

        static bool Has(string? where, string what) => where?.Contains(what, StringComparison.OrdinalIgnoreCase) == true;
        static DateTime Day(string text) => DateTime.ParseExact(text, "d-MMM-yyyy", CultureInfo.InvariantCulture);
    }

    private static List<string> Words(string text)
    {
        var words = new List<string>();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is ' ' or '(' or ')')
            {
                continue;
            }

            var quoted = text[i] == '"';
            var end = quoted ? text.IndexOf('"', i + 1) : text.IndexOfAny([' ', '(', ')'], i);
            end = end < 0 ? text.Length : end;
            words.Add(quoted ? text[(i + 1)..end] : text[i..end]);
            i = end;
        }

        return words;
    }

    private static bool InSet(uint uid, string set) => set.Split(',').Any(range =>
    {
        var ends = range.Split(':').Select(e => e == "*" ? uint.MaxValue : uint.Parse(e, CultureInfo.InvariantCulture)).ToArray();
        return uid >= ends.Min() && uid <= ends.Max();
    });

    private static async Task FetchAsync(FakeFolder folder, string rest, string? structure, int? endsAt, Func<string, Task> send)
    {
        var space = rest.IndexOf(' ');
        var (set, items) = (rest[..space], rest[(space + 1)..]);
        foreach (var (message, index) in folder.Messages.Select((m, i) => (m, i + 1)).Where(p => InSet(p.m.Uid, set)))
        {
            var reply = new List<string> { $"UID {message.Uid}" };
            if (items.Contains("FLAGS"))
            {
                reply.Add($"FLAGS ({string.Join(' ', message.Flags)})");
            }

            if (items.Contains("INTERNALDATE"))
            {
                reply.Add($"INTERNALDATE \"{message.Received.ToString("dd-MMM-yyyy HH:mm:ss", CultureInfo.InvariantCulture)} {message.Received.ToString("zzz", CultureInfo.InvariantCulture).Replace(":", "")}\"");
            }

            if (items.Contains("RFC822.SIZE"))
            {
                reply.Add($"RFC822.SIZE {message.Raw.Length}");
            }

            if (items.Contains("BODYSTRUCTURE"))
            {
                reply.Add("BODYSTRUCTURE " + (structure ?? Structure(message.Mime().Body!)));
            }

            var at = items.IndexOf("BODY.PEEK[", StringComparison.Ordinal);
            if (at >= 0)
            {
                var section = items[(at + 10)..items.IndexOf(']', at)];
                var content = Section(message, section);
                if (endsAt is { } end && !section.StartsWith("HEADER") && content.Length > end)
                {
                    content = content[..end];
                }

                var partial = items.IndexOf('<', at);
                var label = $"BODY[{section}]";
                if (partial >= 0)
                {
                    var numbers = items[(partial + 1)..items.IndexOf('>', partial)].Split('.').Select(int.Parse).ToArray();
                    content = numbers[0] >= content.Length ? "" : content.Substring(numbers[0], Math.Min(numbers[1], content.Length - numbers[0]));
                    label += $"<{numbers[0]}>";
                }

                reply.Add($"{label} {{{content.Length}}}\r\n{content}");
            }

            await send($"* {index} FETCH ({string.Join(' ', reply)})\r\n");
        }
    }

    private static string Section(FakeMessage message, string section)
    {
        if (section.StartsWith("HEADER.FIELDS", StringComparison.OrdinalIgnoreCase))
        {
            var names = Words(section["HEADER.FIELDS".Length..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return string.Concat(message.Mime().Headers.Where(h => names.Contains(h.Field))
                .Select(h => h.Field + ":" + Encoding.Latin1.GetString(h.RawValue))) + "\r\n";
        }

        // As real servers do: nothing means the whole message, and TEXT everything after the headers.
        if (section.Length == 0)
        {
            return message.Raw;
        }

        if (section == "TEXT")
        {
            return message.Raw[(message.Raw.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..];
        }

        MimeEntity part = message.Mime().Body!;
        foreach (var number in section.Split('.').Where(n => int.TryParse(n, out _)).Select(int.Parse))
        {
            part = part is Multipart multipart ? multipart[number - 1] : part;
        }

        using var encoded = new MemoryStream();
        ((MimePart)part).Content!.WriteTo(encoded);
        return Encoding.Latin1.GetString(encoded.ToArray());
    }

    private static string Structure(MimeEntity entity)
    {
        string Quote(string? value) => value is null ? "NIL" : $"\"{value}\"";
        string List(IEnumerable<Parameter> parameters) =>
            parameters.Any() ? $"({string.Join(' ', parameters.Select(p => $"{Quote(p.Name)} {Quote(p.Value)}"))})" : "NIL";
        var disposition = entity.ContentDisposition is { } d ? $"({Quote(d.Disposition)} {List(d.Parameters)})" : "NIL";
        if (entity is Multipart multipart)
        {
            return $"({string.Concat(multipart.Select(Structure))} {Quote(multipart.ContentType.MediaSubtype)} {List(multipart.ContentType.Parameters)} {disposition} NIL NIL)";
        }

        using var encoded = new MemoryStream();
        var part = (MimePart)entity;
        part.Content!.WriteTo(encoded);
        var encoding = part.ContentTransferEncoding switch
        {
            ContentEncoding.Base64 => "BASE64",
            ContentEncoding.QuotedPrintable => "QUOTED-PRINTABLE",
            ContentEncoding.EightBit => "8BIT",
            _ => "7BIT",
        };
        var lines = part is TextPart ? " 1" : "";
        return $"({Quote(part.ContentType.MediaType)} {Quote(part.ContentType.MediaSubtype)} {List(part.ContentType.Parameters)} {Quote(part.ContentId)} NIL \"{encoding}\" {encoded.Length}{lines} NIL {disposition} NIL NIL)";
    }

    internal static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        DropConnections();
        _certificate.Dispose();
        _stop.Dispose();
    }
}
