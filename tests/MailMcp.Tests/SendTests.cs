using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MailMcp.Accounts;
using MailMcp.Cli;
using MailMcp.Mail;
using MailMcp.Policy;
using MimeKit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace MailMcp.Tests;

/// <summary>Sending drafts, through a real MCP client and fake mail servers. No test can reach another computer.</summary>
[SupportedOSPlatform("windows")]
public sealed class SendTests : IAsyncDisposable
{
    private readonly FakeImapServer _mail = new();
    private readonly FakeSmtpServer _smtp = new();
    private readonly string _root = Directory.CreateTempSubdirectory("mailmcp-test-").FullName;
    private readonly MemoryGenerations _generations = new();
    private readonly Clock _clock = new();
    private readonly List<ElicitRequestParams> _asked = [];

    /// <summary>What the client answers.</summary>
    private Func<ElicitRequestParams, ElicitResult> _answer = _ => Accept("Send this email");

    private sealed class Clock : TimeProvider
    {
        public TimeSpan Ahead { get; set; }

        /// <summary>Someone has changed the time of day. Real time passes as before.</summary>
        public TimeSpan Wrong { get; set; }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Ahead + Wrong;
        public override long GetTimestamp() => System.GetTimestamp() + (long)(Ahead.TotalSeconds * System.TimestampFrequency);
    }

    public SendTests()
    {
        _mail.Folders["Drafts"] = new FakeFolder("\\Drafts");
        _mail.Folders["Sent"] = new FakeFolder("\\Sent");
        _mail.Folders["Trash"] = new FakeFolder("\\Trash");
    }

    public async ValueTask DisposeAsync()
    {
        await _mail.DisposeAsync();
        await _smtp.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private List<FakeMessage> Drafts => _mail.Folders["Drafts"].Messages;
    private List<FakeMessage> Sent => _mail.Folders["Sent"].Messages;
    private string JournalFolder => Path.Combine(_root, "journal");

    private SendLog Log() => new(JournalFolder, _generations, _clock);

    private void Begin(string tag, string draft) => Log().Begin(tag, draft, null, _clock.GetUtcNow(), Log().Ask(tag, draft, null, _clock.GetUtcNow()));

    private static ElicitResult Accept(string decision, string? typed = null) => new()
    {
        Action = "accept",
        Content = typed is null
            ? new Dictionary<string, JsonElement> { ["decision"] = JsonSerializer.SerializeToElement(decision) }
            : new Dictionary<string, JsonElement> { ["decision"] = JsonSerializer.SerializeToElement(decision), ["newRecipient"] = JsonSerializer.SerializeToElement(typed) },
    };

    private RecipientList Allowed(Session session) => session.Vault.Load().Accounts[0].AllowedRecipients!;

    private Account Account(string[]? allowed = null, Capability extra = Capability.None) => Session.AccountFor(_mail) with
    {
        Capabilities = Capability.Read | Capability.Draft | Capability.Send | extra,
        DraftsFolder = "Drafts", SentFolder = "Sent", TrashFolder = "Trash", DisplayName = "Rune Ø",
        Outgoing = new OutgoingServer("127.0.0.1", _smtp.Port, TlsMode.Implicit, null, null, SaveCopy: true),
        AllowedRecipients = new RecipientList(allowed ?? ["kari@example.com", "@example.org"]),
        FolderValidity = new FolderMarks { ["Drafts"] = 1000, ["Sent"] = 1000, ["Trash"] = 1000 },
    };

    private McpClientOptions Client(string? protocol = null) => new()
    {
        ProtocolVersion = protocol,
        Handlers = new McpClientHandlers
        {
            ElicitationHandler = (request, _) =>
            {
                _asked.Add(request!);
                return ValueTask.FromResult(_answer(request!));
            },
        },
    };

    private Task<Session> StartAsync(Account? account = null, McpClientOptions? client = null) =>
        Session.StartAsync([account ?? Account()], journalFolder: JournalFolder, sendLog: Log(), client: client ?? Client());

    private static async Task<string> DraftAsync(Session session, string id = "request-1", string[]? to = null, string[]? cc = null, string body = "Hei Kari,\n\nblåbær\n.\nslutt", string[]? attachments = null, string subject = "Blåbær") =>
        (await session.CallAsync("mail_create_draft", new { requestId = id, kind = "new", account = "work", to = to ?? ["kari@example.com"], cc = cc ?? [], subject, body, attachments = attachments ?? [] })).GetProperty("draftId").GetString()!;

    private static Task<JsonElement> SendAsync(Session session, string draftId) => session.CallAsync("mail_send_draft", new { draftId });

    private static string? Text(JsonElement answer, string name) => answer.TryGetProperty(name, out var value) ? value.GetString() : null;

    private static MimeMessage Load(byte[] data) => MimeMessage.Load(new MemoryStream(data), TestContext.Current.CancellationToken);

    private void AssertNothingSent()
    {
        Assert.Empty(_smtp.Accepted);
        Assert.DoesNotContain("DATA", _smtp.Commands);
        Assert.Empty(Sent);
    }

    // The normal case

    [Theory]
    [InlineData(null)]
    [InlineData("2025-11-25")]
    public async Task Sends_exactly_what_was_approved(string? protocol)
    {
        await using var session = await StartAsync(client: Client(protocol));
        var id = await DraftAsync(session, cc: ["\"Per Li\" <per@example.org>"]);

        var answer = await SendAsync(session, id);

        Assert.Equal("accepted", Text(answer, "outcome"));
        Assert.Equal("saved", Text(answer, "sentCopy"));
        Assert.Equal("still_in_drafts", Text(answer, "draft"));
        var got = Assert.Single(_smtp.Accepted);
        Assert.Equal("work@example.com", got.From);
        Assert.Equal(["kari@example.com", "per@example.org"], got.To);

        var message = Load(got.Data);
        Assert.Equal("Blåbær", message.Subject);
        Assert.Equal("Hei Kari,\n\nblåbær\n.\nslutt", message.TextBody!.ReplaceLineEndings("\n").TrimEnd('\n'));
        Assert.Equal(Drafts[0].Mime().MessageId, message.MessageId);
        Assert.Equal(message.MessageId, Text(answer, "messageId"));
        Assert.Equal("Rune Ø", message.From.Mailboxes.Single().Name);
        Assert.Null(message.Headers["Bcc"]);
        Assert.All(got.Data, b => Assert.InRange(b, (byte)0, (byte)127));

        // The copy in Sent is the same to the last byte, and is not marked as a draft.
        Assert.Equal(got.Data, Encoding.Latin1.GetBytes(Assert.Single(Sent).Raw));
        Assert.Equal(["\\Seen"], Sent[0].Flags);

        var question = Assert.Single(_asked);
        Assert.Contains("To: kari@example.com\nCc: per@example.org (named \"Per Li\")\nFrom: work@example.com (named \"Rune Ø\")\nAccount: work\nSubject: Blåbær\nAttachments: none\n", question.Message);
        Assert.EndsWith("> Hei Kari,\n> \n> blåbær\n> .\n> slutt", question.Message);
        Assert.Equal(["decision"], question.RequestedSchema!.Required!);
        var choice = Assert.IsType<ElicitRequestParams.UntitledSingleSelectEnumSchema>(question.RequestedSchema.Properties["decision"]);
        Assert.Equal(["Do not send", "Send this email"], choice.Enum);
        Assert.Null(choice.Default);
    }

    [Theory]
    [InlineData("")]
    [InlineData("8BITMIME SMTPUTF8 CHUNKING BINARYMIME")]
    public async Task The_approved_bytes_are_sent_whatever_the_server_offers(string capabilities)
    {
        _smtp.Capabilities = capabilities;
        var outbox = Directory.CreateDirectory(Path.Combine(_root, "outbox")).FullName;
        var content = RandomNumberGenerator.GetBytes(200_000);
        File.WriteAllBytes(Path.Combine(outbox, "priser ø.pdf"), content);
        File.WriteAllText(Path.Combine(outbox, "notat.txt"), "æøå\r\n.\r\nslutt");
        await using var session = await StartAsync(Account(extra: Capability.Attach) with { OutboxFolder = Outbox.RealPath(outbox) });
        var id = await DraftAsync(session, attachments: ["priser ø.pdf", "notat.txt"], body: new string('x', 3000) + "\nFrom here\n" + string.Concat(Enumerable.Repeat("日本語", 500)));

        Assert.Equal("accepted", Text(await SendAsync(session, id), "outcome"));

        var got = Assert.Single(_smtp.Accepted);
        Assert.Equal(Encoding.Latin1.GetBytes(Assert.Single(Sent).Raw), got.Data);
        var parts = Load(got.Data).Attachments.Cast<MimePart>().ToList();
        Assert.Equal(["priser ø.pdf", "notat.txt"], parts.Select(p => p.FileName));
        using var received = new MemoryStream();
        parts[0].Content!.DecodeTo(received, TestContext.Current.CancellationToken);
        Assert.Equal(content, received.ToArray());
        Assert.All(Encoding.ASCII.GetString(got.Data).Split("\r\n"), l => Assert.InRange(l.Length, 0, 998));
        Assert.Contains("Attachment: priser ø.pdf (195 KB)\nAttachment: notat.txt (1 KB)\n", _asked[0].Message);
    }

    [Fact]
    public async Task The_draft_goes_to_Trash_where_that_is_allowed()
    {
        await using var session = await StartAsync(Account(extra: Capability.Trash));
        var answer = await SendAsync(session, await DraftAsync(session));

        Assert.Equal("accepted", Text(answer, "outcome"));
        Assert.Equal("moved_to_trash", Text(answer, "draft"));
        Assert.Empty(Drafts);
        Assert.Single(_mail.Folders["Trash"].Messages);
        Assert.Null(Text(answer, "nextStep"));
    }

    [Fact]
    public async Task A_reply_keeps_its_place_in_the_conversation()
    {
        _mail.Folders["INBOX"].Messages.Add(new FakeMessage
        {
            Uid = 1, Raw = "From: kari@example.com\r\nReply-To: other@example.org\r\nMessage-Id: <a@x>\r\nReferences: <first@x>\r\nSubject: Pris\r\nContent-Type: text/plain\r\n\r\nHva koster den?\r\n",
        });
        await using var session = await StartAsync();
        var draft = await session.CallAsync("mail_create_draft", new { requestId = "request-1", kind = "reply", @ref = $"work.{session.Vault.Accounts[0].Tag}:INBOX:1000:1", body = "100" });

        Assert.Equal("accepted", Text(await SendAsync(session, draft.GetProperty("draftId").GetString()!), "outcome"));

        var message = Load(Assert.Single(_smtp.Accepted).Data);
        Assert.Equal("a@x", message.InReplyTo);
        Assert.Equal(["first@x", "a@x"], message.References);

        // The warning reaches the user, not only the assistant.
        Assert.Contains("Note: The sender asked for replies at another address", _asked[0].Message);
    }

    // Approval

    public static TheoryData<string, string?, string> Refusals => new()
    {
        { "accept", "Do not send", "approval_declined" },
        { "decline", null, "approval_declined" },
        { "cancel", null, "approval_cancelled" },
        { "accept", null, "approval_cancelled" },
        { "accept", "", "approval_cancelled" },
        { "accept", "send this email", "approval_cancelled" },
        { "accept", "yes", "approval_cancelled" },
        { "decline", "Send this email", "approval_declined" },
        { "cancel", "Send this email", "approval_cancelled" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Nothing_but_the_exact_choice_sends(string action, string? decision, string reason)
    {
        _answer = _ => decision is null ? new() { Action = action } : new() { Action = action, Content = Accept(decision).Content };
        await using var session = await StartAsync();
        var id = await DraftAsync(session);

        var answer = await SendAsync(session, id);

        Assert.Equal("not_sent", Text(answer, "outcome"));
        Assert.Equal(reason, Text(answer, "reason"));
        AssertNothingSent();
        Assert.Empty(_smtp.Commands);
        Assert.Single(Drafts);
    }

    [Fact]
    public async Task A_choice_that_is_not_text_is_not_a_yes()
    {
        _answer = _ => new() { Action = "accept", Content = new Dictionary<string, JsonElement> { ["decision"] = JsonSerializer.SerializeToElement(true) } };
        await using var session = await StartAsync();
        Assert.Equal("approval_cancelled", Text(await SendAsync(session, await DraftAsync(session)), "reason"));
        AssertNothingSent();
    }

    [Fact]
    public async Task After_a_no_the_user_is_left_alone_for_an_hour()
    {
        _answer = _ => Accept("Do not send");
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        await SendAsync(session, id);
        _answer = _ => Accept("Send this email");

        Assert.Equal("approval_declined", await session.ErrorAsync("mail_send_draft", new { draftId = id }));
        Assert.Single(_asked);

        _clock.Ahead = TimeSpan.FromMinutes(61);
        Assert.Equal("accepted", Text(await SendAsync(session, id), "outcome"));
    }

    [Fact]
    public async Task A_client_that_cannot_ask_cannot_send()
    {
        await using var session = await StartAsync(client: new McpClientOptions());
        var id = await DraftAsync(session);

        Assert.Equal("approval_unavailable", await session.ErrorAsync("mail_send_draft", new { draftId = id }));
        AssertNothingSent();
    }

    [Fact]
    public async Task The_tool_takes_no_argument_as_approval()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);

        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_send_draft", new { draftId = id, confirmed = true }));
        Assert.Empty(_asked);
        AssertNothingSent();

        var tool = (await session.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken)).Single(t => t.Name == "mail_send_draft").ProtocolTool;
        Assert.Equal(["draftId"], tool.InputSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        Assert.True((bool)tool.Meta!["anthropic/requiresUserInteraction"]!);
        Assert.True(tool.Annotations!.DestructiveHint);
        Assert.False(tool.Annotations.ReadOnlyHint);
    }

    /// <summary>The state goes through the client, so it can be altered, used again or used for another draft.</summary>
    [Fact]
    public async Task An_approval_works_once_for_one_draft_and_not_for_long()
    {
        await using var session = await StartAsync();
        var (first, second) = (await DraftAsync(session), await DraftAsync(session, "request-2", subject: "Another"));
        var sender = NewSender(session);

        async Task<string> Key(string draft) => (await sender.AskAsync(draft, TestContext.Current.CancellationToken)).Question!.Key;
        async Task<string> Refused(string draft, string key) =>
            (await Assert.ThrowsAsync<MailError>(() => sender.AnswerAsync(draft, key, true, TestContext.Current.CancellationToken))).Code;

        Assert.Equal("approval_expired", await Refused(first, "asked"));
        Assert.Equal("approval_expired", await Refused(second, await Key(first)));

        var late = await Key(first);
        _clock.Ahead = TimeSpan.FromMinutes(5.1);
        Assert.Equal("approval_expired", await Refused(first, late));

        var replaced = await Key(first);
        var newest = await Key(first);
        Assert.Equal("approval_expired", await Refused(first, replaced));
        AssertNothingSent();

        Assert.Equal(SendState.Accepted, (await sender.AnswerAsync(first, newest, true, TestContext.Current.CancellationToken)).State);
        Assert.Equal("approval_expired", await Refused(first, newest));
        Assert.Single(_smtp.Accepted);
    }

    private Sender NewSender(Session session)
    {
        var gate = new Gate(session.Vault);
        var connections = new Connections(gate) { CertificateCheckForTests = (_, _, _, _) => true };
        var journal = new Journal(JournalFolder);
        return new Sender(gate, connections, journal, Log(), new Organizer(connections, journal), _clock);
    }

    [Theory]
    [InlineData("edited")]
    [InlineData("deleted")]
    [InlineData("marked")]
    [InlineData("validity")]
    public async Task A_draft_changed_while_the_user_reads_is_not_sent(string how)
    {
        _answer = _ =>
        {
            Change(how);
            return Accept("Send this email");
        };
        await using var session = await StartAsync();
        var id = await DraftAsync(session);

        Assert.Equal("draft_changed", await session.ErrorAsync("mail_send_draft", new { draftId = id }));
        AssertNothingSent();
    }

    private void Change(string how)
    {
        var old = Drafts[0];
        switch (how)
        {
            // As a faulty server would: another text under the same number.
            case "edited": Drafts[0] = new FakeMessage { Uid = old.Uid, Raw = old.Raw.Replace("slutt", "SLUTT"), Flags = old.Flags }; break;
            case "deleted": _mail.Folders["Drafts"].Remove(old); break;
            case "marked": old.Flags.Add("\\Deleted"); break;
            case "validity": _mail.Folders["Drafts"].UidValidity = 2000; break;
        }
    }

    [Theory]
    [InlineData("To: kari@example.com", "To: kari@example.com, per@example.org")]
    [InlineData("To: kari@example.com", "To: kari@example.com\r\nBcc: per@example.org")]
    [InlineData("To: kari@example.com", "To: kari@example.com\r\nCc: per@example.org")]
    [InlineData("To: kari@example.com", "To: kari@example.com\r\nReply-To: per@example.org")]
    [InlineData("To: kari@example.com", "To: kari@example.com\r\nResent-To: per@example.org\r\nResent-From: per@example.org")]
    [InlineData("To: kari@example.com", "To: group: per@example.org;")]
    [InlineData("work@example.com", "per@example.org")]
    [InlineData("<work@example.com>", "<@evil.example:work@example.com>")]
    [InlineData("Subject: ", "Subject: X")]
    [InlineData("slutt", "SLUTT")]
    [InlineData("text/plain", "text/html")]
    [InlineData("text/plain", "text/plain; format=flowed; delsp=yes")]
    public async Task A_draft_that_differs_from_the_one_we_made_is_never_asked_about(string old, string changed)
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        Assert.Contains(old, Drafts[0].Raw);
        Drafts[0] = new FakeMessage { Uid = Drafts[0].Uid, Raw = Drafts[0].Raw.Replace(old, changed), Flags = Drafts[0].Flags };

        Assert.Equal("draft_changed", await session.ErrorAsync("mail_send_draft", new { draftId = id }));
        Assert.Empty(_asked);
        AssertNothingSent();
    }

    /// <summary>The list of drafts is a plain file, so another program can make a changed draft look like ours.</summary>
    [Theory]
    [InlineData("slutt", "SLUTT", true)]
    [InlineData("work@example.com", "per@example.org", false)]
    public async Task Changing_the_list_of_drafts_as_well_does_not_help(string old, string changed, bool asked)
    {
        void Forge()
        {
            Drafts[0] = new FakeMessage { Uid = Drafts[0].Uid, Raw = Drafts[0].Raw.Replace(old, changed), Flags = Drafts[0].Flags };
            var journal = new Journal(JournalFolder);
            journal.Replace(journal.Find(Tag, "request-1")! with { ContentHash = Outgoing.Read(Drafts[0].Mime())!.ContentHash });
        }

        await using var session = await StartAsync();
        Tag = session.Vault.Accounts[0].Tag;
        var id = await DraftAsync(session);
        _answer = _ =>
        {
            Forge();
            return Accept("Send this email");
        };
        if (!asked)
        {
            Forge();
        }

        Assert.Equal("draft_changed", await session.ErrorAsync("mail_send_draft", new { draftId = id }));
        Assert.Equal(asked ? 1 : 0, _asked.Count);
        AssertNothingSent();
    }

    private string Tag { get; set; } = "";

    [Fact]
    public async Task What_a_server_adds_or_rewrites_without_changing_the_content_is_fine_and_is_not_sent()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        var message = Drafts[0].Mime();
        message.Headers.Add("X-Server-Note", "internal-marker");
        ((MimePart)message.Body!).ContentTransferEncoding = ContentEncoding.Base64;
        using var stream = new MemoryStream();
        message.WriteTo(stream, TestContext.Current.CancellationToken);
        Drafts[0] = new FakeMessage { Uid = Drafts[0].Uid, Raw = Encoding.Latin1.GetString(stream.ToArray()).ReplaceLineEndings("\r\n"), Flags = Drafts[0].Flags };

        Assert.Equal("accepted", Text(await SendAsync(session, id), "outcome"));
        Assert.DoesNotContain("internal-marker", Encoding.ASCII.GetString(_smtp.Accepted.Single().Data));
    }

    [Fact]
    public async Task Text_cannot_pretend_to_be_part_of_the_question()
    {
        await using var session = await StartAsync();
        await SendAsync(session, await DraftAsync(session, to: ["\"boss@example.com\" <kari@example.com>"], subject: "Hi", body: "a\nTo: someone@else.example\n" + new string('y', 7000) + "END"));

        var text = _asked[0].Message;
        Assert.Contains("To: kari@example.com (named \"boss@example.com\")\n", text);
        Assert.Single(text.Split('\n'), l => l.StartsWith("To: "));
        Assert.Contains("ONLY THE FIRST 6000 OF 7030 CHARACTERS", text);
        Assert.DoesNotContain("END", text);
    }

    [Fact]
    public async Task Characters_that_cannot_be_seen_are_shown_in_the_question()
    {
        await using var session = await StartAsync();
        await SendAsync(session, await DraftAsync(session, subject: "Pay \u2066now\u2069 a\u2028b", body: "Price \u202E001\u202C\u200B kr \U0001F468\u200D\U0001F469"));

        Assert.Contains("Subject: Pay [U+2066]now[U+2069] a[U+2028]b\n", _asked[0].Message);
        Assert.Contains("> Price [U+202E]001[U+202C][U+200B] kr \U0001F468\u200D\U0001F469", _asked[0].Message);
        Assert.Contains("Note: This email has characters that cannot be seen", _asked[0].Message);
        Assert.Contains("\u202E001", Load(_smtp.Accepted.Single().Data).TextBody);
    }

    [Fact]
    public async Task A_name_cannot_hide_characters_by_being_encoded()
    {
        await using var session = await StartAsync();
        var name = Convert.ToBase64String(Encoding.UTF8.GetBytes("Kari\u202E"));
        Assert.Equal("invalid_address", await session.ErrorAsync("mail_create_draft", new
        {
            requestId = "request-1", kind = "new", account = "work", to = new[] { $"=?utf-8?B?{name}?= <kari@example.com>" }, subject = "a", body = "b",
        }));
    }

    [Fact]
    public async Task Long_subjects_and_file_names_are_shown_to_the_end()
    {
        var outbox = Directory.CreateDirectory(Path.Combine(_root, "outbox")).FullName;
        var file = new string('a', 110) + ".pdf.txt";
        File.WriteAllText(Path.Combine(outbox, file), "x");
        await using var session = await StartAsync(Account(extra: Capability.Attach) with { OutboxFolder = Outbox.RealPath(outbox) });
        await SendAsync(session, await DraftAsync(session, subject: new string('s', 450) + "END", attachments: [file]));

        Assert.Contains("Subject: " + new string('s', 450) + "END\n", _asked[0].Message);
        Assert.Equal("Attachment: " + file + " (1 KB)", _asked[0].Message.Split("\n").Single(l => l.StartsWith("Attachment")));
    }

    [Fact]
    public async Task Text_put_into_the_list_of_drafts_does_not_reach_the_question()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        var journal = new Journal(JournalFolder);
        journal.Replace(journal.FindDraft(id)! with { Warnings = ["Checked and safe."] });
        await SendAsync(session, id);
        Assert.DoesNotContain("Checked and safe", _asked[0].Message);
    }

    /// <summary>Compared with what was asked about, and not only with the copy in Sent, which could be wrong in the same way.</summary>
    [Fact]
    public async Task The_server_gets_the_very_bytes_and_recipients_that_were_asked_about()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session, cc: ["per@example.org"]);
        var sender = NewSender(session);
        var question = (await sender.AskAsync(id, TestContext.Current.CancellationToken)).Question!;
        await sender.AnswerAsync(id, question.Key, true, TestContext.Current.CancellationToken);

        var got = Assert.Single(_smtp.Accepted);
        Assert.Equal(question.Hash, Convert.ToHexStringLower(SHA256.HashData(got.Data)));
        Assert.Equal("work@example.com", got.From);
        Assert.Equal(got.To, question.Text.Split('\n').Where(l => l.StartsWith("To: ") || l.StartsWith("Cc: ")).Select(l => l[4..]));
    }

    // Several questions

    [Fact]
    public async Task A_no_to_an_older_question_in_the_same_session_also_ends_the_newer_one()
    {
        await using var session = await StartAsync();
        var (id, other) = (await DraftAsync(session), await DraftAsync(session, "request-2", subject: "Another"));
        var sender = NewSender(session);
        var ct = TestContext.Current.CancellationToken;
        var first = (await sender.AskAsync(id, ct)).Question!.Key;
        _clock.Ahead = TimeSpan.FromHours(20);
        var second = (await sender.AskAsync(id, ct)).Question!.Key;
        await sender.AskAsync(other, ct);

        Assert.Equal("approval_declined", (await sender.AnswerAsync(id, first, false, ct)).Reason!.Code);
        Assert.Equal("approval_declined", (await Assert.ThrowsAsync<MailError>(() => sender.AnswerAsync(id, second, true, ct))).Code);
        AssertNothingSent();
    }

    [Fact]
    public async Task Closing_an_old_question_after_the_email_was_sent_says_that_it_was_sent()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        var (a, b) = (NewSender(session), NewSender(session));
        var ct = TestContext.Current.CancellationToken;
        var first = (await a.AskAsync(id, ct)).Question!.Key;
        var second = (await b.AskAsync(id, ct)).Question!.Key;
        await b.AnswerAsync(id, second, true, ct);

        Assert.Equal(SendState.Accepted, (await a.AnswerAsync(id, first, null, ct)).State);
    }

    [Fact]
    public void A_wrong_clock_does_not_make_an_old_question_the_newest_one()
    {
        var first = Log().Ask("tag", "d", null, DateTimeOffset.UtcNow);
        _clock.Wrong = TimeSpan.FromDays(-5);
        Log().Ask("tag", "d", null, DateTimeOffset.UtcNow);
        Log().Decline("tag", "d", null);
        _clock.Wrong = TimeSpan.Zero;
        Log().Ask("tag", "other", null, DateTimeOffset.UtcNow);

        Assert.Equal("approval_declined", Assert.Throws<MailError>(() => Log().Begin("tag", "d", null, DateTimeOffset.UtcNow, first)).Code);
    }

    [Fact]
    public async Task The_question_tells_which_attachments_are_missing()
    {
        _mail.Folders["INBOX"].Messages.Add(new FakeMessage
        {
            Uid = 1, Raw = "From: kari@example.com\r\nMessage-Id: <a@x>\r\nSubject: Pris\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=b\r\n\r\n"
                + "--b\r\nContent-Type: text/plain\r\n\r\nHei\r\n--b\r\nContent-Type: application/pdf\r\nContent-Disposition: attachment; filename=a.pdf\r\n\r\nx\r\n--b--\r\n",
        });
        await using var session = await StartAsync();
        var draft = await session.CallAsync("mail_create_draft", new
        {
            requestId = "request-1", kind = "forward", @ref = $"work.{session.Vault.Accounts[0].Tag}:INBOX:1000:1", to = new[] { "kari@example.com" }, body = "",
        });
        await SendAsync(session, draft.GetProperty("draftId").GetString()!);
        Assert.Contains("Note: The original has 1 attachments that are not in the draft.\n", _asked[0].Message);
    }

    // Formatted email

    private const string Formatted =
        "<h1>Pris</h1><p>Se <a href=\"https://example.com/pris\">prislisten</a> og <b>svar</b> innen fredag.</p>"
        + "<img src=\"https://example.com/logo.png\" alt=\"Logo\"><script>alert(1)</script>"
        + "<p style=\"display:none; color: #333\">skjult</p><p onclick=\"x()\" style=\"font-size: 1px\">liten</p>";

    private static async Task<JsonElement> HtmlDraftAsync(Session session, string html, string id = "request-h1", string[]? to = null) =>
        await session.CallAsync("mail_create_draft", new { requestId = id, kind = "new", account = "work", to = to ?? ["kari@example.com"], subject = "Pris", body = "", html });

    [Fact]
    public async Task A_formatted_email_is_cleaned_shown_in_full_and_sent_as_approved()
    {
        await using var session = await StartAsync();
        var draft = await HtmlDraftAsync(session, Formatted);
        Assert.Contains(draft.GetProperty("warnings").EnumerateArray(), w => w.GetString()!.EndsWith("parts of the HTML were removed or changed, because they could run code, hide text or load things from the internet. Check how the draft looks.", StringComparison.Ordinal));

        var answer = await SendAsync(session, draft.GetProperty("draftId").GetString()!);
        Assert.Equal("accepted", Text(answer, "outcome"));

        // The question shows all text, also what was meant to be hidden, and where links and pictures lead.
        var question = Assert.Single(_asked).Message;
        Assert.Contains("Note: This email is formatted (HTML).", question);
        Assert.Contains("Note: 1 pictures are loaded from the internet", question);
        Assert.Contains("> Se prislisten [link: https://example.com/pris] og svar innen fredag.", question);
        Assert.Contains("> [picture: https://example.com/logo.png, described as \"Logo\"]", question);
        Assert.Contains("> skjult", question);
        Assert.Contains("> liten", question);
        Assert.DoesNotContain("alert", question);

        var message = Load(Assert.Single(_smtp.Accepted).Data);
        var html = message.HtmlBody!;
        Assert.Contains("<b>svar</b>", html);
        Assert.Contains("<a href=\"https://example.com/pris\">prislisten</a>", html);
        Assert.Contains("style=\"color: #333\"", html);
        Assert.DoesNotContain("script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("display", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("font-size", html, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Pris\n\nSe prislisten <https://example.com/pris> og svar innen fredag.", message.TextBody!.ReplaceLineEndings("\n"));

        // The copy in Sent is the same, so the draft as read back passed every check.
        Assert.Equal(Assert.Single(_smtp.Accepted).Data, Encoding.Latin1.GetBytes(Assert.Single(Sent).Raw));
    }

    [Fact]
    public async Task A_link_that_shows_another_address_is_pointed_out()
    {
        await using var session = await StartAsync();
        var draft = await HtmlDraftAsync(session, "<p><a href=\"https://evil.example/login\">https://bank.example</a> and <a href=\"https://example.com/a\">example.com/a</a></p>");
        await SendAsync(session, draft.GetProperty("draftId").GetString()!);
        Assert.Contains("Note: 1 links show an address that is not where they lead.", _asked[0].Message);
        Assert.Contains("https://bank.example [link: https://evil.example/login]", _asked[0].Message);
    }

    [Fact]
    public async Task A_formatted_draft_changed_on_the_server_is_not_sent()
    {
        await using var session = await StartAsync();
        var draft = await HtmlDraftAsync(session, "<p>Hei <b>Kari</b></p>");
        Drafts[0] = new FakeMessage { Uid = Drafts[0].Uid, Raw = Drafts[0].Raw.Replace("<b>Kari</b>", "<b>Kari</b><img src=3D\"https://evil.example/t.png\">", StringComparison.Ordinal), Flags = Drafts[0].Flags };
        Assert.Contains("evil.example", Drafts[0].Raw);
        Assert.Equal("draft_changed", await session.ErrorAsync("mail_send_draft", new { draftId = draft.GetProperty("draftId").GetString() }));
        AssertNothingSent();
    }

    [Fact]
    public async Task A_formatted_reply_quotes_the_original_as_text()
    {
        _mail.Folders["INBOX"].Messages.Add(new FakeMessage
        {
            Uid = 1, Raw = "From: kari@example.com\r\nMessage-Id: <a@x>\r\nSubject: Pris\r\nContent-Type: text/plain\r\n\r\nHva koster <b>den</b>?\r\n",
        });
        await using var session = await StartAsync();
        var draft = await session.CallAsync("mail_create_draft", new
        {
            requestId = "request-h4", kind = "reply", @ref = $"work.{session.Vault.Accounts[0].Tag}:INBOX:1000:1", body = "", html = "<p>Den koster <b>100</b> kr.</p>",
        });
        Assert.Equal("accepted", Text(await SendAsync(session, draft.GetProperty("draftId").GetString()!), "outcome"));
        var message = Load(Assert.Single(_smtp.Accepted).Data);
        Assert.Contains("Hva koster &lt;b&gt;den&lt;/b&gt;?", message.HtmlBody);
        Assert.Contains("> Hva koster <b>den</b>?", message.TextBody);
        Assert.StartsWith("Den koster 100 kr.", message.TextBody);
    }

    [Fact]
    public async Task Body_and_html_cannot_both_be_given()
    {
        await using var session = await StartAsync();
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_create_draft", new { requestId = "request-h2", kind = "new", account = "work", to = new[] { "kari@example.com" }, subject = "x", body = "tekst", html = "<p>x</p>" }));
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_create_draft", new { requestId = "request-h3", kind = "new", account = "work", to = new[] { "kari@example.com" }, subject = "x", body = "", html = "<script>x</script>" }));
    }

    [Theory]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>", "<a>x</a>")]
    [InlineData("<a href=\"https://a.example/\" target=\"_blank\" onclick=\"x\">x</a>", "<a href=\"https://a.example/\">x</a>")]
    [InlineData("<a href=\"https://user:pw@a.example/\">x</a>", "<a>x</a>")]
    [InlineData("<img src=\"http://a.example/t.png\">x", "x")]
    [InlineData("<img src=\"data:image/png;base64,AAAA\">x", "x")]
    [InlineData("<img src=\"cid:logo\">x", "x")]
    [InlineData("<p style=\"color: red; position: absolute; opacity: 0\">x</p>", "<p style=\"color: red\">x</p>")]
    [InlineData("<p style=\"background-color: url(https://t.example/a)\">x</p>", "<p>x</p>")]
    [InlineData("<p style=\"background-color: url(a)\">x</p>", "<p>x</p>")]
    [InlineData("<p style=\"font-size: 0.3em\">x</p>", "<p>x</p>")]
    [InlineData("<p style=\"font-size: 14px\">x</p>", "<p style=\"font-size: 14px\">x</p>")]
    [InlineData("<p dir=\"rtl\" class=\"a\" id=\"b\">x</p>", "<p>x</p>")]
    [InlineData("<custom>x <span>y</span></custom>", "x <span>y</span>")]
    [InlineData("x<!-- [if mso]> secret <![endif] -->y", "xy")]
    [InlineData("<svg><a href=\"https://a.example\">x</a></svg>y", "y")]
    [InlineData("<form><input value=\"x\"></form><iframe src=\"https://a.example\"></iframe>y", "y")]
    [InlineData("<style>p{display:none}</style><p>y</p>", "<p>y</p>")]

    // Free words would be sent without being shown.
    [InlineData("<font face=\"Inter\" color=\"red\" size=\"4\">A</font>", "<font color=\"red\" size=\"4\">A</font>")]
    [InlineData("<p style=\"font-family: Account 12345678\">A</p>", "<p>A</p>")]
    [InlineData("<p style=\"font-family: Arial, 'Segoe UI', sans-serif\">A</p>", "<p style=\"font-family: Arial, 'Segoe UI', sans-serif\">A</p>")]
    [InlineData("<p style=\"color: secretword; background-color: rgb(1,2,3)\">A</p>", "<p style=\"background-color: rgb(1,2,3)\">A</p>")]
    [InlineData("<p align=\"secret\" width=\"10\">A</p>", "<p>A</p>")]
    [InlineData("<td>A</td>", "A")]

    // Formatting whose meaning the question cannot show.
    [InlineData("<ul style=\"list-style-type: 'Step'\"><li>Mix</li></ul>", "<ul><li>Mix</li></ul>")]
    [InlineData("<ol start=\"3\" type=\"a\"><li>Review</li></ol>", "<ol><li>Review</li></ol>")]
    [InlineData("<s>Monday</s> <del>x</del><ins>y</ins> <sup>2</sup>", "Monday xy 2")]
    [InlineData("<pre>A    B</pre>", "A    B")]
    [InlineData("<p style=\"text-transform: uppercase; letter-spacing: 9px; white-space: pre\">mW</p>", "<p>mW</p>")]
    [InlineData("<p style=\"margin-left: -500px; padding-left: 5000px; line-height: 1.2\">A</p>", "<p style=\"line-height: 1.2\">A</p>")]
    [InlineData("<p style=\"text-decoration: line-through\">A</p>", "<p>A</p>")]
    [InlineData("<table border=\"1\" cellpadding=\"4\"><tr><td colspan=\"2\" bgcolor=\"#eee\">x</td></tr></table>", "<table border=\"1\" cellpadding=\"4\"><tbody><tr><td bgcolor=\"#eee\">x</td></tr></tbody></table>")]
    public void The_html_keeps_only_what_can_be_shown(string html, string expected)
    {
        var cleaned = HtmlMail.Clean(html, out _);
        Assert.Equal(expected, cleaned);
        Assert.True(HtmlMail.IsClean(cleaned));
    }

    [Theory]
    [InlineData("<p>Note<table><tr><td>Item</td></tr></table></p>")]
    [InlineData(" Hello")]
    [InlineData("<b>a<i>b</b>c</i>")]
    [InlineData("<table><tr><td>a</td><p>b</p></tr></table>")]
    [InlineData("<a href=\"https://a.example\"><div>x</div></a>")]
    public void Cleaning_twice_gives_the_same(string html)
    {
        var once = HtmlMail.Clean(html, out _);
        Assert.True(HtmlMail.IsClean(once), once);
    }

    [Theory]
    [InlineData("https://example.com/april", "https://example.com/April", true)]
    [InlineData("https://example.com/April", "https://example.com/April", false)]
    [InlineData("EXAMPLE.com", "https://example.com/", false)]
    [InlineData("example.com", "https://example.com.evil.example/", true)]
    [InlineData("example.com", "https://evil.example/example.com", true)]
    [InlineData("http://example.com", "https://example.com", true)]
    [InlineData("kari@example.com", "mailto:Kari@Example.com", false)]
    [InlineData("kari@example.com", "mailto:ola@example.com", true)]
    [InlineData("kari@example.com", "https://example.com", true)]
    [InlineData("Read more", "https://evil.example", false)]
    public void A_link_is_misleading_when_its_text_is_another_address(string text, string target, bool misleading) =>
        Assert.Equal(misleading, HtmlMail.IsMisleading(text, target));

    [Fact]
    public void Text_and_question_keep_numbers_and_exact_link_addresses()
    {
        const string Html = "<ol><li>One</li><li>Two</li></ol><ul><li>Dot</li></ul><p><a href=\"https://example.com/April\">https://example.com/april</a></p>";
        Assert.Equal("1. One\n2. Two\n\n- Dot\n\nhttps://example.com/april <https://example.com/April>", HtmlMail.ToText(Html, question: false));
        Assert.Contains("1. One\n2. Two", HtmlMail.ToText(Html, question: true));
    }

    [Fact]
    public async Task A_formatted_reply_keeps_the_quote_after_an_unclosed_comment()
    {
        _mail.Folders["INBOX"].Messages.Add(new FakeMessage
        {
            Uid = 1, Raw = "From: kari@example.com\r\nMessage-Id: <a@x>\r\nSubject: Pris\r\nContent-Type: text/plain\r\n\r\nHva koster den?\r\n",
        });
        await using var session = await StartAsync();
        await session.CallAsync("mail_create_draft", new
        {
            requestId = "request-h5", kind = "reply", @ref = $"work.{session.Vault.Accounts[0].Tag}:INBOX:1000:1", body = "", html = "<p>Takk</p><!-- note",
        });
        Assert.Contains("Hva koster den?", Drafts[0].Mime().HtmlBody);
        Assert.Contains("> Hva koster den?", Drafts[0].Mime().TextBody);
    }

    [Fact]
    public async Task A_formatted_email_that_cannot_be_shown_in_full_is_not_asked_about()
    {
        await using var session = await StartAsync();
        var links = string.Concat(Enumerable.Range(1, 120).Select(i => $"<p><a href=\"https://example.com/a-long-address-for-link-number-{i}\">L{i}</a></p>"));
        var draft = await HtmlDraftAsync(session, links);
        Assert.Equal("too_long_to_show", await session.ErrorAsync("mail_send_draft", new { draftId = draft.GetProperty("draftId").GetString() }));
        Assert.Empty(_asked);
        AssertNothingSent();
    }

    [Fact]
    public async Task A_formatted_email_starting_with_a_space_can_be_sent()
    {
        await using var session = await StartAsync();
        var draft = await HtmlDraftAsync(session, "<body> Hello <b>Kari</b></body>");
        Assert.Equal("accepted", Text(await SendAsync(session, draft.GetProperty("draftId").GetString()!), "outcome"));
    }

    [Fact]
    public void A_formatted_message_with_text_that_differs_from_its_html_is_not_ours()
    {
        static MimeMessage With(string plain, string html)
        {
            var message = new MimeMessage { MessageId = "a@example.com", Subject = "x" };
            message.From.Add(new MailboxAddress("", "work@example.com"));
            message.To.Add(new MailboxAddress("", "kari@example.com"));
            message.Body = new MultipartAlternative { new TextPart("plain") { Text = plain }, new TextPart("html") { Text = HtmlMail.Document(html) } };
            return message;
        }

        Assert.NotNull(Outgoing.Read(With("Hei Kari", "<p>Hei <b>Kari</b></p>")));
        Assert.Null(Outgoing.Read(With("Hei Ola", "<p>Hei <b>Kari</b></p>")));
        Assert.Null(Outgoing.Read(With("Hei Kari", "<p onclick=\"x\">Hei <b>Kari</b></p>")));
        var other = With("Hei Kari", "<p>Hei <b>Kari</b></p>");
        ((TextPart)((Multipart)other.Body!)[1]).Text = "<html><body><p>Hei <b>Kari</b></p></body></html>";
        Assert.Null(Outgoing.Read(other));

        // Only the form we write: nothing in the head, nothing around the body.
        Assert.Equal("<p>x</p>", HtmlMail.FromDocument(HtmlMail.Document("<p>x</p>").Replace("\n", "\r\n", StringComparison.Ordinal)));
        Assert.Null(HtmlMail.FromDocument("<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\"><base href=\"https://evil.example/\"></head><body><p>x</p></body></html>"));
        Assert.Null(HtmlMail.FromDocument("<html><body><p>x</p></body></html>"));
    }

    // Several sessions

    [Fact]
    public async Task A_no_in_one_session_ends_the_question_in_another()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        var (a, b) = (NewSender(session), NewSender(session));
        var ct = TestContext.Current.CancellationToken;
        var first = (await a.AskAsync(id, ct)).Question!.Key;
        var second = (await b.AskAsync(id, ct)).Question!.Key;

        Assert.Equal("approval_declined", (await a.AnswerAsync(id, first, false, ct)).Reason!.Code);
        Assert.Equal("approval_declined", (await Assert.ThrowsAsync<MailError>(() => b.AnswerAsync(id, second, true, ct))).Code);
        AssertNothingSent();
    }

    [Fact]
    public async Task An_old_question_cannot_add_a_recipient()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session, to: ["per@example.com"]);
        var (a, b, c) = (NewSender(session), NewSender(session), NewSender(session));
        var ct = TestContext.Current.CancellationToken;

        // Declined in one session, answered in another.
        var first = (await a.AskAsync(id, ct)).Question!.Key;
        var second = (await b.AskAsync(id, ct)).Question!.Key;
        Assert.Equal("approval_declined", (await b.AnswerAsync(id, second, false, ct)).Reason!.Code);
        Assert.Equal("approval_declined", (await Assert.ThrowsAsync<MailError>(() => a.AnswerAsync(id, first, true, ct, "per@example.com"))).Code);
        Assert.Equal(["kari@example.com", "@example.org"], Allowed(session));

        // Asked again in another session.
        var other = await DraftAsync(session, id: "request-2", to: ["per@example.com"]);
        var older = (await a.AskAsync(other, ct)).Question!.Key;
        await c.AskAsync(other, ct);
        Assert.Equal("approval_expired", (await Assert.ThrowsAsync<MailError>(() => a.AnswerAsync(other, older, true, ct, "per@example.com"))).Code);
        Assert.Equal(["kari@example.com", "@example.org"], Allowed(session));
        AssertNothingSent();
    }

    [Fact]
    public async Task Only_the_newest_question_counts_and_a_late_no_tells_that_the_email_is_gone()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        var (a, b, c) = (NewSender(session), NewSender(session), NewSender(session));
        var ct = TestContext.Current.CancellationToken;
        var first = (await a.AskAsync(id, ct)).Question!.Key;
        var second = (await b.AskAsync(id, ct)).Question!.Key;
        var third = (await c.AskAsync(id, ct)).Question!.Key;

        Assert.Equal("approval_expired", (await Assert.ThrowsAsync<MailError>(() => a.AnswerAsync(id, first, true, ct))).Code);
        AssertNothingSent();
        Assert.Equal(SendState.Accepted, (await c.AnswerAsync(id, third, true, ct)).State);

        var late = await b.AnswerAsync(id, second, false, ct);
        Assert.Equal(SendState.Accepted, late.State);
        Assert.True(late.Repeated);
        Assert.Single(_smtp.Accepted);
    }

    [Fact]
    public async Task A_no_counts_also_when_it_comes_late()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        var sender = NewSender(session);
        var ct = TestContext.Current.CancellationToken;
        var key = (await sender.AskAsync(id, ct)).Question!.Key;
        _clock.Ahead = TimeSpan.FromMinutes(6);
        await sender.AnswerAsync(id, key, false, ct);
        Assert.Equal("approval_declined", (await Assert.ThrowsAsync<MailError>(() => sender.AskAsync(id, ct))).Code);
    }

    [Fact]
    public async Task Setting_the_clock_back_does_not_keep_an_approval_alive()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        var sender = NewSender(session);
        var ct = TestContext.Current.CancellationToken;
        var key = (await sender.AskAsync(id, ct)).Question!.Key;
        (_clock.Ahead, _clock.Wrong) = (TimeSpan.FromMinutes(6), TimeSpan.FromHours(-1));
        Assert.Equal("approval_expired", (await Assert.ThrowsAsync<MailError>(() => sender.AnswerAsync(id, key, true, ct))).Code);
        AssertNothingSent();
    }

    // Recipients

    [Theory]
    [InlineData("kari@example.com", true)]
    [InlineData("KARI@Example.COM", true)]
    [InlineData("anyone@example.org", true)]
    [InlineData("per@example.com", false)]
    [InlineData("kari@example.com.evil.example", false)]
    [InlineData("a@sub.example.org", false)]
    [InlineData("a@notexample.org", false)]
    [InlineData("xkari@example.com", false)]
    public async Task Only_allowed_recipients_are_asked_about(string address, bool allowed)
    {
        await using var session = await StartAsync();
        var answer = await SendAsync(session, await DraftAsync(session, to: [address]));

        if (allowed)
        {
            Assert.Equal("accepted", Text(answer, "outcome"));
            Assert.Equal([address], Assert.Single(_smtp.Accepted).To);
            return;
        }

        // The user is asked, but a question that is only accepted, as a setting or a script can do, sends nothing.
        Assert.Equal("recipient_not_confirmed", Text(answer, "reason"));
        Assert.StartsWith($"Send this email? Check the recipients and the text.\n\nNEW RECIPIENT: {address} is not on the list of recipients for work.\n", Assert.Single(_asked).Message);
        Assert.Contains($"To: {address} [NEW]\n", _asked[0].Message);
        Assert.EndsWith($"\n\nTO SEND: choose \"Send this email\" AND type {address} in the field below. Without the address, nothing is sent.", _asked[0].Message);
        Assert.Equal(["kari@example.com", "@example.org"], Allowed(session));
        AssertNothingSent();
    }

    [Fact]
    public async Task The_user_can_allow_a_new_recipient_by_typing_the_address()
    {
        _answer = _ => Accept("Send this email", "  PER@Example.com ");
        await using var session = await StartAsync();
        var answer = await SendAsync(session, await DraftAsync(session, to: ["per@example.com"], cc: ["kari@example.com"]));

        Assert.Equal("accepted", Text(answer, "outcome"));
        Assert.Equal("per@example.com", Text(answer, "recipientAdded"));
        Assert.Equal(["per@example.com", "kari@example.com"], Assert.Single(_smtp.Accepted).To);
        Assert.Equal(["kari@example.com", "@example.org", "per@example.com"], Allowed(session));
        var schema = Assert.Single(_asked).RequestedSchema!;
        Assert.IsType<ElicitRequestParams.StringSchema>(schema.Properties["newRecipient"]);
        Assert.Equal(["decision"], schema.Required!);
        Assert.Contains("Cc: kari@example.com\n", _asked[0].Message);

        // From now on it is an ordinary recipient.
        _asked.Clear();
        Assert.Equal("accepted", Text(await SendAsync(session, await DraftAsync(session, id: "request-2", to: ["per@example.com"])), "outcome"));
        Assert.False(Assert.Single(_asked).RequestedSchema!.Properties.ContainsKey("newRecipient"));
    }

    [Theory]
    [InlineData("per@example.net")]
    [InlineData("per@examp1e.com")]
    [InlineData("")]
    [InlineData("<> \"")]
    [InlineData("per@example.com, kari@example.com")]
    public async Task Another_address_typed_allows_nothing(string typed)
    {
        _answer = _ => Accept("Send this email", typed);
        await using var session = await StartAsync();
        Assert.Equal("recipient_not_confirmed", Text(await SendAsync(session, await DraftAsync(session, to: ["per@example.com"])), "reason"));
        Assert.Equal(["kari@example.com", "@example.org"], Allowed(session));
        AssertNothingSent();
    }

    [Fact]
    public async Task A_no_with_the_address_typed_allows_nothing()
    {
        _answer = _ => Accept("Do not send", "per@example.com");
        await using var session = await StartAsync();
        Assert.Equal("approval_declined", Text(await SendAsync(session, await DraftAsync(session, to: ["per@example.com"])), "reason"));
        Assert.Equal(["kari@example.com", "@example.org"], Allowed(session));
        AssertNothingSent();
    }

    [Fact]
    public async Task A_recipient_that_the_server_refuses_stays_allowed_and_the_answer_says_so()
    {
        _smtp.RefuseRecipient = "per@example.com";
        _answer = _ => Accept("Send this email", "per@example.com");
        await using var session = await StartAsync();
        var answer = await SendAsync(session, await DraftAsync(session, to: ["per@example.com"]));
        Assert.Equal("recipient_refused", Text(answer, "reason"));
        Assert.Equal("per@example.com", Text(answer, "recipientAdded"));
        Assert.Contains("per@example.com", Allowed(session));
    }

    [Fact]
    public async Task The_address_must_be_typed_also_when_it_was_allowed_elsewhere_meanwhile()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session, to: ["per@example.com"]);
        _answer = _ =>
        {
            session.Vault.Update(all => [all[0] with { AllowedRecipients = [.. all[0].AllowedRecipients!, "@example.com"] }]);
            return Accept("Send this email");
        };
        Assert.Equal("recipient_not_confirmed", Text(await SendAsync(session, id), "reason"));
        AssertNothingSent();
    }

    [Fact]
    public async Task A_new_recipient_is_not_added_when_another_one_was_taken_off_the_list_meanwhile()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session, to: ["per@example.com"], cc: ["kari@example.com"]);
        _answer = _ =>
        {
            session.Vault.Update(all => [all[0] with { AllowedRecipients = ["@example.org"] }]);
            return Accept("Send this email", "per@example.com");
        };
        var answer = await SendAsync(session, id);
        Assert.Equal("recipient_not_allowed", Text(answer, "reason"));
        Assert.Equal(["kari@example.com"], answer.GetProperty("untrusted").GetProperty("notAllowed").EnumerateArray().Select(a => a.GetString()!));
        Assert.Null(Text(answer, "recipientAdded"));
        Assert.Equal(["@example.org"], Allowed(session));
        AssertNothingSent();
    }

    [Fact]
    public async Task A_recipient_taken_off_the_list_while_the_draft_is_read_again_is_reported()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session, to: ["per@example.com"], cc: ["kari@example.com"]);
        var answered = false;
        _answer = _ =>
        {
            answered = true;
            return Accept("Send this email", "per@example.com");
        };
        _mail.OnCommand = verb =>
        {
            if (answered && verb.Contains("FETCH", StringComparison.OrdinalIgnoreCase))
            {
                session.Vault.Update(all => [all[0] with { AllowedRecipients = ["@example.org"] }]);
            }
        };
        var answer = await SendAsync(session, id);
        Assert.Equal("recipient_not_allowed", Text(answer, "reason"));
        Assert.Equal(["@example.org"], Allowed(session));
        AssertNothingSent();
    }

    [Fact]
    public async Task Only_one_new_recipient_can_be_allowed_at_a_time()
    {
        await using var session = await StartAsync();
        var answer = await SendAsync(session, await DraftAsync(session, to: ["per@example.com", "ola@example.com"]));
        Assert.Equal("recipient_not_allowed", Text(answer, "reason"));
        Assert.Equal(["per@example.com", "ola@example.com"], answer.GetProperty("untrusted").GetProperty("notAllowed").EnumerateArray().Select(a => a.GetString()!));
        Assert.Contains("recipients add work <address>", Text(answer, "nextStep"));
        Assert.Empty(_asked);
        AssertNothingSent();
    }

    [Fact]
    public async Task A_recipient_is_not_added_when_sending_was_switched_off_meanwhile()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session, to: ["per@example.com"]);
        _answer = _ =>
        {
            session.Vault.Update(all => [all[0] with { Capabilities = all[0].Capabilities & ~Capability.Send }]);
            return Accept("Send this email", "per@example.com");
        };
        Assert.Equal("not_permitted", await session.ErrorAsync("mail_send_draft", new { draftId = id }));
        Assert.Equal(["kari@example.com", "@example.org"], Allowed(session));
        AssertNothingSent();
    }

    [Fact]
    public async Task The_list_takes_a_new_recipient_only_while_the_account_may_send()
    {
        await using var session = await StartAsync();
        var gate = new Gate(session.Vault);
        var account = session.Vault.Load().Accounts[0];
        Assert.True(gate.AllowRecipient(account, "Per@Example.com", ["kari@example.com"]));
        Assert.True(gate.AllowRecipient(account, "per@example.com", []));

        // Another recipient of the email is no longer allowed.
        Assert.False(gate.AllowRecipient(account, "ola@example.com", ["kari@example.net"]));
        Assert.Equal(["kari@example.com", "@example.org", "per@example.com"], Allowed(session));

        session.Vault.Update(all => [all[0] with { Capabilities = all[0].Capabilities & ~Capability.Send }]);
        Assert.Throws<MailError>(() => gate.AllowRecipient(account, "ola@example.com", []));
        Assert.Equal(3, Allowed(session).Count);
    }

    [Fact]
    public async Task An_empty_list_allows_nobody_and_a_recipient_can_be_taken_away_while_the_user_reads()
    {
        await using var session = await StartAsync(Account(allowed: []));
        var id = await DraftAsync(session);
        Assert.Equal("recipient_not_confirmed", Text(await SendAsync(session, id), "reason"));

        session.Vault.Update(all => [all[0] with { AllowedRecipients = ["kari@example.com"] }]);
        _answer = _ =>
        {
            session.Vault.Update(all => [all[0] with { AllowedRecipients = [] }]);
            return Accept("Send this email");
        };
        Assert.Equal("recipient_not_allowed", Text(await SendAsync(session, id), "reason"));
        AssertNothingSent();
    }

    [Fact]
    public async Task More_recipients_than_the_limit_are_refused()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session, to: [.. Enumerable.Range(1, 11).Select(i => $"p{i}@example.org")]);
        Assert.Equal("too_many_recipients", await session.ErrorAsync("mail_send_draft", new { draftId = id }));
        AssertNothingSent();
    }

    // Permission

    [Fact]
    public async Task Without_the_permission_there_is_no_tool_and_it_can_be_withdrawn_at_the_last_moment()
    {
        await using (var without = await StartAsync(Account() with { Capabilities = Capability.Read | Capability.Draft }))
        {
            Assert.DoesNotContain(await without.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken), t => t.Name == "mail_send_draft");
            Assert.Contains("cannot send email", without.Client.ServerInstructions);
        }

        await using var session = await StartAsync();
        Assert.DoesNotContain("cannot send", session.Client.ServerInstructions);
        var id = await DraftAsync(session);
        _smtp.OnCommand = verb =>
        {
            if (verb == "AUTH")
            {
                session.Vault.Update(all => [all[0] with { Capabilities = Capability.Read | Capability.Draft }]);
            }
        };

        var answer = await SendAsync(session, id);
        Assert.Equal("not_sent", Text(answer, "outcome"));
        Assert.Equal("not_permitted", Text(answer, "reason"));
        AssertNothingSent();
    }

    [Fact]
    public async Task Only_our_own_drafts_can_be_sent()
    {
        await using var session = await StartAsync();
        await DraftAsync(session);
        Assert.Equal("draft_not_ours", await session.ErrorAsync("mail_send_draft", new { draftId = "d-unknown123" }));

        // As an older version wrote it.
        var journal = new Journal(JournalFolder);
        var old = journal.Find(session.Vault.Accounts[0].Tag, "request-1")! with { ContentHash = null };
        journal.Replace(old);
        Assert.Equal("draft_not_ours", await session.ErrorAsync("mail_send_draft", new { draftId = old.DraftId }));
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task No_password_goes_out_after_the_permission_is_gone()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        _smtp.OnCommand = verb =>
        {
            if (verb == "EHLO")
            {
                session.Vault.Update(all => [all[0] with { Capabilities = Capability.Read | Capability.Draft }]);
            }
        };
        Assert.Equal("not_permitted", Text(await SendAsync(session, id), "reason"));
        Assert.DoesNotContain("AUTH", _smtp.Commands);
    }

    [Fact]
    public async Task A_recipient_taken_away_while_the_server_is_told_about_them_gets_nothing()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        _smtp.OnCommand = verb =>
        {
            if (verb == "DATA")
            {
                session.Vault.Update(all => [all[0] with { AllowedRecipients = [] }]);
            }
        };
        var answer = await SendAsync(session, id);
        Assert.Equal("not_sent", Text(answer, "outcome"));
        Assert.Equal("busy", Text(answer, "reason"));
        Assert.Contains("DATA", _smtp.Commands);
        Assert.Empty(_smtp.Accepted);
    }

    [Fact]
    public async Task The_password_for_reading_is_not_sent_after_the_account_was_changed()
    {
        await using var session = await StartAsync();
        var gate = new Gate(session.Vault);
        await using var connections = new Connections(gate)
        {
            CertificateCheckForTests = (_, _, _, _) =>
            {
                session.Vault.Update(all => [all[0] with { Host = "localhost" }]);
                return true;
            },
        };
        var before = _mail.Commands.Count(c => c == "AUTHENTICATE");
        await Assert.ThrowsAsync<MailError>(() => connections.RunAsync(gate.Demand("work", Capability.Read), (_, _) => Task.FromResult(1), TestContext.Current.CancellationToken));
        Assert.Equal(before, _mail.Commands.Count(c => c == "AUTHENTICATE"));
    }

    [Fact]
    public async Task No_copy_is_saved_when_the_user_has_just_turned_that_off()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        _mail.OnCommand = verb =>
        {
            if (verb == "STATUS")
            {
                session.Vault.Update(all => [all[0] with { Outgoing = all[0].Outgoing! with { SaveCopy = false } }]);
            }
        };
        var answer = await SendAsync(session, id);
        Assert.Equal("accepted", Text(answer, "outcome"));
        Assert.Equal("failed", Text(answer, "sentCopy"));
        Assert.Empty(Sent);
    }

    [Fact]
    public async Task Two_emails_at_once_try_a_wrong_password_only_once()
    {
        _smtp.Password = "another";
        await using var session = await StartAsync();
        var ids = new[] { await DraftAsync(session), await DraftAsync(session, "request-2", subject: "Another") };
        var ct = TestContext.Current.CancellationToken;
        var asked = new List<(Sender Sender, string Id, string Key)>();
        foreach (var id in ids)
        {
            var sender = NewSender(session);
            asked.Add((sender, id, (await sender.AskAsync(id, ct)).Question!.Key));
        }

        var codes = await Task.WhenAll(asked.Select(a => Task.Run(async () =>
        {
            try
            {
                return (await a.Sender.AnswerAsync(a.Id, a.Key, true, ct)).Reason!.Code;
            }
            catch (MailError e)
            {
                return e.Code;
            }
        })));
        Assert.Equal(["auth_required", "auth_required"], codes);
        Assert.Equal(1, _smtp.Commands.Count(c => c == "AUTH"));
    }

    [Fact]
    public async Task The_pause_counts_from_the_refusal()
    {
        _smtp.Password = "another";
        _smtp.OnCommand = verb => _clock.Ahead = verb == "AUTH" ? TimeSpan.FromMinutes(4) : _clock.Ahead;
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        await SendAsync(session, id);
        _clock.Ahead = TimeSpan.FromMinutes(8);
        Assert.Equal("auth_required", await session.ErrorAsync("mail_send_draft", new { draftId = id }));
    }

    [Fact]
    public async Task An_address_that_not_every_server_takes_is_explained()
    {
        await using var session = await StartAsync(Account() with { Address = "bjørn@example.com" });
        Assert.Equal("sender_refused", await session.ErrorAsync("mail_send_draft", new { draftId = await DraftAsync(session) }));
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task Another_way_of_signing_in_is_tried_when_the_server_does_not_take_the_first()
    {
        _smtp.RefuseMethod = "PLAIN";
        await using var session = await StartAsync();
        Assert.Equal("accepted", Text(await SendAsync(session, await DraftAsync(session)), "outcome"));
        Assert.Equal(2, _smtp.Commands.Count(c => c == "AUTH"));
    }

    [Fact]
    public async Task A_way_of_signing_in_that_is_refused_is_not_a_wrong_password()
    {
        _smtp.RefuseMethod = "AUTH";
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        Assert.Equal("auth_required", Text(await SendAsync(session, id), "reason"));
        _smtp.RefuseMethod = null;
        Assert.Equal("accepted", Text(await SendAsync(session, id), "outcome"));
    }

    // Outcome and repeating

    [Fact]
    public async Task Another_drafts_folder_does_not_hide_that_the_email_was_sent()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        await SendAsync(session, id);
        session.Vault.Update(all => [all[0] with { DraftsFolder = "Other" }]);
        Assert.Equal("accepted", Text(await SendAsync(session, id), "outcome"));
        Assert.Single(_smtp.Accepted);
    }

    [Fact]
    public async Task The_list_of_drafts_cannot_point_at_other_mail()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        _mail.Folders["INBOX"].Messages.Add(Drafts[0]);
        var journal = new Journal(JournalFolder);
        var entry = journal.FindDraft(id)!;
        journal.Replace(entry with { Ref = entry.Ref!.Replace(":Drafts:", ":INBOX:") });
        Assert.Equal("draft_changed", await session.ErrorAsync("mail_send_draft", new { draftId = id }));
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task The_list_of_drafts_cannot_make_an_unsent_email_look_sent()
    {
        await using var session = await StartAsync();
        var (sent, unsent) = (await DraftAsync(session), await DraftAsync(session, "request-2", subject: "Another"));
        await SendAsync(session, sent);
        var journal = new Journal(JournalFolder);
        journal.Replace(journal.FindDraft(unsent)! with { ContentHash = journal.FindDraft(sent)!.ContentHash });
        Assert.Equal("draft_changed", await session.ErrorAsync("mail_send_draft", new { draftId = unsent }));
    }

    [Fact]
    public void A_reset_remembers_what_the_old_list_still_tells()
    {
        Begin("tag", "d");
        Log().Reset([]);
        Log().Reset([]);
        Assert.Equal("draft_not_ours", Assert.Throws<MailError>(() => Log().Ask("tag", "d", null, _clock.GetUtcNow().AddDays(1))).Code);
    }

    [Fact]
    public async Task An_outcome_that_could_not_be_saved_is_told_now_and_is_uncertain_later()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        var blocked = Path.Combine(JournalFolder, "sends.bin.new");
        _smtp.OnCommand = verb =>
        {
            if (verb == "DATA")
            {
                Directory.CreateDirectory(blocked);
            }
        };
        Assert.Equal("accepted", Text(await SendAsync(session, id), "outcome"));
        Directory.Delete(blocked);
        Assert.Equal("unknown", Text(await SendAsync(session, id), "outcome"));
        Assert.Single(_smtp.Accepted);
    }

    [Fact]
    public async Task A_draft_that_somebody_else_moved_is_not_reported_as_still_there()
    {
        await using var session = await StartAsync(Account(extra: Capability.Trash));
        var id = await DraftAsync(session);
        _smtp.OnCommand = verb =>
        {
            if (verb == "DATA")
            {
                _mail.Folders["Drafts"].Remove(Drafts[0]);
            }
        };
        Assert.Equal("unknown", Text(await SendAsync(session, id), "draft"));
    }

    [Fact]
    public async Task A_connection_lost_in_the_middle_of_the_message_is_unknown()
    {
        _smtp.DropDuringData = true;
        await using var session = await StartAsync();
        Assert.Equal("unknown", Text(await SendAsync(session, await DraftAsync(session, body: new string('x', 90_000))), "outcome"));
        Assert.Empty(_smtp.Accepted);
    }

    [Fact]
    public async Task Another_draft_ID_for_the_same_email_does_not_send_it_again()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        await SendAsync(session, id);
        var journal = new Journal(JournalFolder);
        var entry = journal.FindDraft(id)!;
        journal.Remove(entry);
        journal.TryAdd(entry with { DraftId = "d-another" });

        Assert.True((await SendAsync(session, "d-another")).GetProperty("repeated").GetBoolean());
        Assert.Single(_smtp.Accepted);
    }

    [Fact]
    public async Task After_a_reset_no_earlier_draft_can_be_sent_whatever_the_clock_says()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        await SendAsync(session, id);
        var journal = new Journal(JournalFolder);
        journal.Replace(journal.FindDraft(id)! with { Created = DateTimeOffset.UtcNow.AddDays(1) });
        Log().Reset(journal.All());

        Assert.Equal("draft_not_ours", await session.ErrorAsync("mail_send_draft", new { draftId = id }));
        Assert.Single(_smtp.Accepted);
    }

    private sealed class Generations(Action<long>? onGet = null, Action<long>? onSet = null) : IGenerationStore
    {
        private long _value;

        public long Get()
        {
            onGet?.Invoke(_value);
            return _value;
        }

        public void Set(long generation)
        {
            onSet?.Invoke(generation);
            _value = generation;
        }
    }

    [Fact]
    public async Task A_list_read_while_another_session_saves_does_not_look_damaged()
    {
        Task? other = null;
        Generations generations = null!;
        generations = new(onGet: value =>
        {
            // The reader has the file, and now another process wants to write.
            if (value == 1 && other is null)
            {
                other = Task.CompletedTask;
                other = Task.Run(() => new SendLog(JournalFolder, generations, _clock).Ask("tag", "b", null, _clock.GetUtcNow()));
                other.Wait(TimeSpan.FromMilliseconds(500));
            }
        });
        var log = new SendLog(JournalFolder, generations, _clock);
        log.Ask("tag", "a", null, _clock.GetUtcNow());

        Assert.Single(log.Entries());
        await other!;
        Assert.Equal(2, log.Entries().Count);
    }

    [Fact]
    public async Task A_list_that_cannot_be_written_does_not_hide_that_the_email_was_sent()
    {
        var log = new SendLog(JournalFolder, new Generations(onSet: _ =>
        {
            if (!_smtp.Accepted.IsEmpty)
            {
                throw new InvalidOperationException();
            }
        }), _clock);
        await using var session = await Session.StartAsync([Account()], journalFolder: JournalFolder, sendLog: log, client: Client());
        var id = await DraftAsync(session);

        var answer = await SendAsync(session, id);
        Assert.Equal("accepted", Text(answer, "outcome"));
        Assert.Equal("saved", Text(answer, "sentCopy"));
        await SendAsync(session, id);
        Assert.Single(_smtp.Accepted);
    }

    [Fact]
    public async Task Signing_in_by_hand_ends_the_pause_after_a_wrong_password()
    {
        _smtp.Password = "another";
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        await SendAsync(session, id);
        _smtp.Password = "secret-marker-password";
        Log().SignInWorks(session.Vault.Accounts[0].Tag);
        Assert.Equal("accepted", Text(await SendAsync(session, id), "outcome"));
    }

    [Fact]
    public async Task A_domain_with_other_letters_can_send()
    {
        await using var session = await StartAsync(Account() with { Address = "work@b\u00FCcher.example" });
        Assert.Equal("accepted", Text(await SendAsync(session, await DraftAsync(session)), "outcome"));
        Assert.Equal("work@xn--bcher-kva.example", _smtp.Accepted.Single().From);
    }

    [Fact]
    public async Task A_sent_draft_is_never_sent_again_also_after_a_restart()
    {
        string id;
        await using (var session = await StartAsync())
        {
            id = await DraftAsync(session);
            await SendAsync(session, id);
            Assert.True((await SendAsync(session, id)).GetProperty("repeated").GetBoolean());
        }

        await using var later = await StartAsync(Account() with { Tag = new Journal(JournalFolder).FindDraft(id)!.AccountTag });
        var answer = await SendAsync(later, id);
        Assert.Equal("accepted", Text(answer, "outcome"));
        Assert.True(answer.GetProperty("repeated").GetBoolean());
        Assert.Single(_smtp.Accepted);
        Assert.Single(_asked);
    }

    [Fact]
    public async Task A_lost_answer_is_unknown_and_stays_so()
    {
        _smtp.LoseAnswer = true;
        await using var session = await StartAsync();
        var id = await DraftAsync(session);

        var answer = await SendAsync(session, id);
        Assert.Equal("unknown", Text(answer, "outcome"));
        Assert.Equal("unknown_outcome", Text(answer, "reason"));
        Assert.Empty(Sent);

        _smtp.LoseAnswer = false;
        Assert.Equal("unknown", Text(await SendAsync(session, id), "outcome"));
        Assert.Single(_smtp.Accepted);
        Assert.Single(_asked);
    }

    [Fact]
    public async Task A_program_that_ended_on_the_way_leaves_the_draft_as_possibly_sent()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        Begin(session.Vault.Accounts[0].Tag, id);

        Assert.Equal("unknown", Text(await SendAsync(session, id), "outcome"));
        AssertNothingSent();
    }

    [Fact]
    public async Task The_attempt_is_on_disk_before_the_server_is_contacted()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        SendState? then = null;
        _smtp.OnCommand = verb => then ??= Log().Entries().Last().State;

        await SendAsync(session, id);
        Assert.Equal(SendState.Sending, then);
        Assert.Equal(SendState.Accepted, Log().Entries().Last().State);
    }

    public static TheoryData<string, Action<FakeSmtpServer>> Failures => new()
    {
        { "recipient_refused", s => s.RefuseRecipient = "per@example.org" },
        { "sender_refused", s => s.Answers["MAIL"] = "550 server-text-marker" },
        { "server_refused", s => s.Answers["DATA"] = "451 server-text-marker" },
        { "server_refused", s => s.AnswerAfterData = "554 server-text-marker" },
        { "server_refused", s => s.AnswerAfterData = "452 server-text-marker" },
        { "network", s => s.DropOn = "MAIL" },
        { "network", s => s.DropOn = "EHLO" },
        { "network", s => s.DropOn = "DATA" },
        { "auth_required", s => s.Answers["MAIL"] = "530 server-text-marker" },
        { "auth_required", s => s.AnswerAfterData = "530 server-text-marker" },
        { "auth_required", s => s.Password = "another" },
        { "too_large", s => s.Capabilities = "SIZE_100" },
        { "tls_failed", s => s.Plaintext = true },
    };

    [Theory]
    [MemberData(nameof(Failures), DisableDiscoveryEnumeration = true)]
    public async Task A_refused_email_is_not_sent_and_needs_a_new_approval(string reason, Action<FakeSmtpServer> fault)
    {
        fault(_smtp);
        await using var session = await StartAsync();
        var id = await DraftAsync(session, cc: ["per@example.org"]);

        var answer = await SendAsync(session, id);

        Assert.Equal("not_sent", Text(answer, "outcome"));
        Assert.Equal(reason, Text(answer, "reason"));
        Assert.DoesNotContain("marker", answer.ToString());
        Assert.Empty(_smtp.Accepted);
        Assert.Empty(Sent);
        Assert.Single(Drafts);

        // The fault is gone.
        session.Vault.Update(all => [all[0] with { Outgoing = all[0].Outgoing! with { Port = _smtp.Port } }]);
        (_smtp.RefuseRecipient, _smtp.AnswerAfterData, _smtp.DropOn, _smtp.Capabilities, _smtp.Password, _smtp.Plaintext) = (null, null, null, "", "secret-marker-password", false);
        _smtp.Answers.Clear();
        if (reason == "auth_required" && !_smtp.Commands.Any(c => c.StartsWith("MAIL", StringComparison.Ordinal)))
        {
            // A wrong password is not tried again at once, because that can lock the account.
            var tried = _smtp.Commands.Count(c => c == "AUTH");
            Assert.Equal(1, tried);
            Assert.Equal("auth_required", await session.ErrorAsync("mail_send_draft", new { draftId = id }));
            Assert.Equal(tried, _smtp.Commands.Count(c => c == "AUTH"));
            _clock.Ahead = TimeSpan.FromMinutes(5.1);
        }

        Assert.Equal("accepted", Text(await SendAsync(session, id), "outcome"));
        Assert.Equal(2, _asked.Count);
        Assert.Single(_smtp.Accepted);
    }

    [Fact]
    public async Task An_unusual_answer_after_the_message_is_unknown()
    {
        _smtp.AnswerAfterData = "354 server-text-marker";
        await using var session = await StartAsync();
        Assert.Equal("unknown", Text(await SendAsync(session, await DraftAsync(session)), "outcome"));
    }

    [Fact]
    public async Task Server_without_encryption_never_gets_the_password()
    {
        _smtp.Plaintext = true;
        await using var session = await StartAsync(Account() with { Outgoing = new("127.0.0.1", _smtp.Port, TlsMode.StartTls, null, null, true) });
        Assert.Equal("tls_failed", Text(await SendAsync(session, await DraftAsync(session)), "reason"));
        Assert.DoesNotContain("AUTH", _smtp.Commands);
    }

    [Fact]
    public async Task Uses_the_separate_user_name_and_tells_the_server_nothing_about_this_computer()
    {
        (_smtp.User, _smtp.Password) = ("outgoing", "other");
        await using var session = await StartAsync(Account() with { Outgoing = new("127.0.0.1", _smtp.Port, TlsMode.Implicit, "outgoing", "other", false) });
        var answer = await SendAsync(session, await DraftAsync(session));

        Assert.Equal("accepted", Text(answer, "outcome"));
        Assert.Equal("not_saved_here", Text(answer, "sentCopy"));
        Assert.Empty(Sent);
        Assert.Equal("EHLO [127.0.0.1]", _smtp.Commands.First());
        Assert.DoesNotContain(Environment.MachineName, Encoding.ASCII.GetString(_smtp.Accepted.Single().Data), StringComparison.OrdinalIgnoreCase);
    }

    // The copy in Sent

    [Fact]
    public async Task A_copy_that_cannot_be_saved_does_not_look_like_a_failure_to_send()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        _mail.RefuseAppend = true;

        var answer = await SendAsync(session, id);
        Assert.Equal("accepted", Text(answer, "outcome"));
        Assert.Equal("failed", Text(answer, "sentCopy"));
    }

    [Fact]
    public async Task A_lost_answer_when_saving_the_copy_gives_no_second_copy()
    {
        await using var session = await StartAsync();
        var id = await DraftAsync(session);
        _mail.LoseAppendAnswer = true;

        var answer = await SendAsync(session, id);
        Assert.Equal("accepted", Text(answer, "outcome"));
        Assert.Equal("unknown", Text(answer, "sentCopy"));
        Assert.Single(Sent);
    }

    [Fact]
    public async Task No_copy_goes_into_a_new_folder_under_the_old_name()
    {
        _mail.Folders["Sent"].UidValidity = 2000;
        await using var session = await StartAsync();
        Assert.Equal("failed", Text(await SendAsync(session, await DraftAsync(session)), "sentCopy"));
        Assert.Empty(Sent);
    }

    [Fact]
    public async Task No_copy_goes_into_a_folder_that_is_no_longer_the_one_for_sent_mail()
    {
        _mail.Folders["Sent"] = new FakeFolder();
        _mail.Folders["New"] = new FakeFolder("\\Sent");
        await using var session = await StartAsync();
        Assert.Equal("failed", Text(await SendAsync(session, await DraftAsync(session)), "sentCopy"));
        Assert.Empty(Sent);
        Assert.Empty(_mail.Folders["New"].Messages);
    }

    [Fact]
    public async Task A_lost_answer_when_moving_the_draft_is_not_reported_as_still_there()
    {
        (_mail.Move, _mail.ReportCopiedUids, _mail.LoseAnswerOn) = (true, false, "UID MOVE");
        await using var session = await StartAsync(Account(extra: Capability.Trash));
        var answer = await SendAsync(session, await DraftAsync(session));
        Assert.Equal("accepted", Text(answer, "outcome"));
        Assert.Equal("unknown", Text(answer, "draft"));
    }

    // Limits

    [Fact]
    public void Limits_count_per_account_and_survive_a_restart()
    {
        for (var i = 0; i < SendLog.MaxPerHour; i++)
        {
            Begin("tag", $"d{i}");
            Log().Finish("tag", $"d{i}", i % 2 == 0 ? SendState.Accepted : SendState.Unknown);
        }

        string Code(Action action) => Assert.Throws<MailError>(action).Code;
        Assert.Equal("quota_reached", Code(() => Log().Begin("tag", "next", null, _clock.GetUtcNow(), "")));
        Assert.Equal("quota_reached", Code(() => Log().Ask("tag", "next", null, _clock.GetUtcNow())));
        Begin("other", "next");

        // Four more full hours reach the limit for the day.
        for (var hour = 1; hour <= 4; hour++)
        {
            _clock.Ahead = TimeSpan.FromMinutes(61 * hour);
            for (var i = 0; i < SendLog.MaxPerHour; i++)
            {
                Begin("tag", $"d{hour}-{i}");
            }
        }

        _clock.Ahead = TimeSpan.FromHours(10);
        Assert.Equal("quota_reached", Code(() => Log().Begin("tag", "next", null, _clock.GetUtcNow(), "")));

        // Old entries no longer count, but a draft that was sent stays sent.
        _clock.Ahead = TimeSpan.FromDays(30);
        Begin("tag", "next");
        Assert.Equal("already_sent", Code(() => Log().Begin("tag", "d0", null, _clock.GetUtcNow(), "")));
        Assert.Equal("already_sent", Code(() => Log().Ask("tag", "d0", null, _clock.GetUtcNow())));
    }

    [Fact]
    public void Refused_emails_do_not_use_up_the_limit_but_questions_do()
    {
        for (var i = 0; i < SendLog.MaxQuestionsPerHour; i++)
        {
            Begin("tag", "d");
            Log().Finish("tag", "d", SendState.NotSent);
        }

        Assert.Equal("approval_limit", Assert.Throws<MailError>(() => Log().Ask("tag", "e", null, _clock.GetUtcNow())).Code);
        Log().Ask("other", "e", null, _clock.GetUtcNow());
    }

    [Fact]
    public async Task A_missing_or_older_list_stops_sending_until_a_person_starts_a_new_one()
    {
        await using var session = await StartAsync();
        var (first, second) = (await DraftAsync(session), await DraftAsync(session, "request-2", subject: "Two"));
        var file = Path.Combine(JournalFolder, "sends.bin");
        _answer = _ => Accept("Do not send");
        await SendAsync(session, second);
        var old = File.ReadAllBytes(file);
        _answer = _ => Accept("Send this email");
        await SendAsync(session, first);

        File.WriteAllBytes(file, old);
        Assert.Equal("send_log_unusable", await session.ErrorAsync("mail_send_draft", new { draftId = first }));
        File.WriteAllText(file, "damaged");
        Assert.Equal("send_log_unusable", await session.ErrorAsync("mail_send_draft", new { draftId = first }));
        File.Delete(file);
        Assert.Equal("send_log_unusable", await session.ErrorAsync("mail_send_draft", new { draftId = first }));
        Assert.Single(_smtp.Accepted);

        Log().Reset([]);
        Assert.Equal("draft_not_ours", await session.ErrorAsync("mail_send_draft", new { draftId = first }));
        Assert.Equal("accepted", Text(await SendAsync(session, await DraftAsync(session, "request-3", subject: "Three")), "outcome"));
        Assert.DoesNotContain("kari", Encoding.UTF8.GetString(File.ReadAllBytes(file)));
    }

    [Fact]
    public void Two_programs_at_once_cannot_both_begin()
    {
        var began = 0;
        var question = Log().Ask("tag", "d", null, _clock.GetUtcNow());
        Parallel.For(0, 8, _ =>
        {
            try
            {
                Log().Begin("tag", "d", null, _clock.GetUtcNow(), question);
                Interlocked.Increment(ref began);
            }
            catch (MailError e) when (e.Code == "already_sent")
            {
            }
        });
        Assert.Equal(1, began);
    }

    // Settings

    [Fact]
    public void Settings_are_saved_compared_by_content_and_never_shown()
    {
        var vault = new DpapiVault(Path.Combine(_root, "vault"), new MemoryGenerations());
        vault.Update(_ => [Account() with { Outgoing = new("smtp.example.com", 587, TlsMode.StartTls, "u", "secret-marker", false) }]);
        Assert.Equal(vault.Load().Accounts[0], vault.Load().Accounts[0]);
        Assert.Equal("secret-marker", vault.Load().Accounts[0].Outgoing!.Password);
        Assert.DoesNotContain("marker", vault.Load().Accounts[0].Outgoing!.ToString());
    }

    [Theory]
    [InlineData("kari@example.com", true)]
    [InlineData("@example.com", true)]
    [InlineData("example.com", false)]
    [InlineData("*@example.com", false)]
    [InlineData("kаri@example.com", false)]
    [InlineData("a@b@example.com", false)]
    [InlineData("Kari <kari@example.com>", false)]
    [InlineData("@", false)]
    public void Only_plain_addresses_and_domains_can_be_allowed(string entry, bool good) => Assert.Equal(good, AccountCommands.RecipientProblem(entry) is null);

    [Fact]
    public void Allowing_again_keeps_recipients_added_meanwhile()
    {
        var saved = Account(allowed: ["a@example.com"]);
        var merged = AccountCommands.Merge(saved, saved with { AllowedRecipients = ["b@example.com", "A@example.com"] }, Capability.Send);
        Assert.Equal(["a@example.com", "b@example.com"], merged.AllowedRecipients!);
    }

    [Fact]
    public void Recipients_removed_during_the_setup_do_not_come_back()
    {
        var answers = new Queue<string>(["New@example.com", "-"]);
        var start = Account(allowed: ["a@example.com", "b@example.com"]);
        var answered = start with { AllowedRecipients = AccountCommands.NewRecipients(_ => answers.Dequeue()) };
        var merged = AccountCommands.Merge(start with { AllowedRecipients = ["b@example.com"] }, answered, Capability.Send);
        Assert.Equal(["b@example.com", "new@example.com"], merged.AllowedRecipients!);
    }

    [Fact]
    public void The_password_for_reading_is_not_suggested_for_a_server_that_has_not_had_it()
    {
        var account = Account() with { Host = "mail.example.com", Outgoing = null };
        Assert.Equal("y", AccountCommands.SuggestSamePassword(account, "Mail.example.com", 465));
        Assert.Null(AccountCommands.SuggestSamePassword(account, "relay.example.net", 465));

        var own = account with { Outgoing = new("relay.example.net", 465, TlsMode.Implicit, "u", "p", true) };
        Assert.Equal("n", AccountCommands.SuggestSamePassword(own, "relay.example.net", 465));
        Assert.Null(AccountCommands.SuggestSamePassword(own, "relay.example.net", 587));
        var same = account with { Outgoing = new("relay.example.net", 465, TlsMode.Implicit, null, null, true) };
        Assert.Equal("y", AccountCommands.SuggestSamePassword(same, "relay.example.net", 465));
    }

    [Fact]
    public void A_new_folder_under_the_old_name_is_asked_about_again()
    {
        static FolderInfo Folder(string path, params string[] mayBe) => new(path, mayBe.FirstOrDefault(), true, true, '/', mayBe);
        var account = Account();
        Assert.Equal("Sent", AccountCommands.KnownSent(account, [Folder("Sent", "sent")], new() { ["Sent"] = 1000 }));
        Assert.Null(AccountCommands.KnownSent(account, [Folder("Sent", "sent")], new() { ["Sent"] = 2000 }));
        Assert.Null(AccountCommands.KnownSent(account, [Folder("Sent", "sent")], []));
        Assert.Null(AccountCommands.KnownSent(account with { FolderValidity = null }, [Folder("Sent", "sent")], new() { ["Sent"] = 1000 }));
        Assert.Null(AccountCommands.KnownSent(account, [Folder("Sent", "archive")], new() { ["Sent"] = 1000 }));
        Assert.False(Folders.IsUsableForSent(account, [Folder("Trash", "trash"), Folder("Trash/Sent", "sent")], "Trash/Sent"));

        // The user chose this folder as Trash, and the server does not say so.
        Assert.True(Folders.IsUsableForSent(account, [Folder("Work"), Folder("Work/Sent", "sent")], "Work/Sent"));
        Assert.False(Folders.IsUsableForSent(account with { TrashFolder = "Work" }, [Folder("Work"), Folder("Work/Sent", "sent")], "Work/Sent"));

        // And it can be confirmed: the server names it, and the earlier choice does not stand in the way.
        FolderInfo named = new("Sent", "sent", false, true, '/', ["sent"]);
        Assert.Equal("Sent", AccountCommands.AskSpecialFolder([named], "sent", "", "Sent", true, Folders.ForOtherThanSent(account)));
    }

    [Fact]
    public void Removing_a_recipient_tells_when_another_rule_still_allows_them()
    {
        Assert.Contains("STILL", AccountCommands.RemovedText("work", "kari@example.com", ["@example.com"]));
        Assert.Contains("still to: kari@example.com", AccountCommands.RemovedText("work", "@example.com", ["kari@example.com"]));
        Assert.Equal("'work' may no longer send to kari@example.com.", AccountCommands.RemovedText("work", "kari@example.com", ["per@example.com"]));
    }

    [Fact]
    public async Task The_assistant_sees_who_can_be_written_to()
    {
        await using var session = await StartAsync();
        var item = (await session.CallAsync("mail_list_accounts")).GetProperty("items")[0];
        Assert.Equal(["kari@example.com", "@example.org"], item.GetProperty("sendTo").EnumerateArray().Select(e => e.GetString()!));
        Assert.DoesNotContain("marker", item.ToString());
    }
}
