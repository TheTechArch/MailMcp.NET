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
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Ahead;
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

    private static ElicitResult Accept(string decision) =>
        new() { Action = "accept", Content = new Dictionary<string, JsonElement> { ["decision"] = JsonSerializer.SerializeToElement(decision) } };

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
        Assert.Contains("To: kari@example.com\nCc: per@example.org (named \"Per Li\")\nFrom: work@example.com\nSubject: Blåbær\nAttachments: none\n", question.Message);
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
    [InlineData("Subject: ", "Subject: X")]
    [InlineData("slutt", "SLUTT")]
    [InlineData("text/plain", "text/html")]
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
        var answer = await SendAsync(session, await DraftAsync(session, to: ["kari@example.com"], cc: address == "KARI@Example.COM" ? [] : [address]));

        if (allowed)
        {
            Assert.Equal("accepted", Text(answer, "outcome"));
            return;
        }

        Assert.Equal("recipient_not_allowed", Text(answer, "reason"));
        Assert.Equal([address], answer.GetProperty("untrusted").GetProperty("notAllowed").EnumerateArray().Select(a => a.GetString()!));
        Assert.Empty(_asked);
        AssertNothingSent();
    }

    [Fact]
    public async Task An_empty_list_allows_nobody_and_a_recipient_can_be_taken_away_while_the_user_reads()
    {
        await using var session = await StartAsync(Account(allowed: []));
        var id = await DraftAsync(session);
        Assert.Equal("recipient_not_allowed", Text(await SendAsync(session, id), "reason"));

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

    // Outcome and repeating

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
        Log().Begin(session.Vault.Accounts[0].Tag, id, DateTimeOffset.UtcNow);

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
        Assert.Equal("by_server", Text(answer, "sentCopy"));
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

    // Limits

    [Fact]
    public void Limits_count_per_account_and_survive_a_restart()
    {
        for (var i = 0; i < SendLog.MaxPerHour; i++)
        {
            Log().Begin("tag", $"d{i}", _clock.GetUtcNow());
            Log().Finish("tag", $"d{i}", i % 2 == 0 ? SendState.Accepted : SendState.Unknown);
        }

        string Code(Action action) => Assert.Throws<MailError>(action).Code;
        Assert.Equal("quota_reached", Code(() => Log().Begin("tag", "next", _clock.GetUtcNow())));
        Assert.Equal("quota_reached", Code(() => Log().Ask("tag", "next", _clock.GetUtcNow())));
        Log().Begin("other", "next", _clock.GetUtcNow());

        // Four more full hours reach the limit for the day.
        for (var hour = 1; hour <= 4; hour++)
        {
            _clock.Ahead = TimeSpan.FromMinutes(61 * hour);
            for (var i = 0; i < SendLog.MaxPerHour; i++)
            {
                Log().Begin("tag", $"d{hour}-{i}", _clock.GetUtcNow());
            }
        }

        _clock.Ahead = TimeSpan.FromHours(10);
        Assert.Equal("quota_reached", Code(() => Log().Begin("tag", "next", _clock.GetUtcNow())));

        // Old entries no longer count, but a draft that was sent stays sent.
        _clock.Ahead = TimeSpan.FromDays(30);
        Log().Begin("tag", "next", _clock.GetUtcNow());
        Assert.Equal("already_sent", Code(() => Log().Begin("tag", "d0", _clock.GetUtcNow())));
    }

    [Fact]
    public void Refused_emails_do_not_use_up_the_limit_but_questions_do()
    {
        for (var i = 0; i < SendLog.MaxQuestionsPerHour; i++)
        {
            Log().Ask("tag", "d", _clock.GetUtcNow());
            Log().Begin("tag", "d", _clock.GetUtcNow());
            Log().Finish("tag", "d", SendState.NotSent);
        }

        Assert.Equal("approval_limit", Assert.Throws<MailError>(() => Log().Ask("tag", "e", _clock.GetUtcNow())).Code);
        Log().Ask("other", "e", _clock.GetUtcNow());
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

        Log().Reset();
        Assert.Equal("draft_not_ours", await session.ErrorAsync("mail_send_draft", new { draftId = first }));
        Assert.Equal("accepted", Text(await SendAsync(session, await DraftAsync(session, "request-3", subject: "Three")), "outcome"));
        Assert.DoesNotContain("kari", Encoding.UTF8.GetString(File.ReadAllBytes(file)));
    }

    [Fact]
    public void Two_programs_at_once_cannot_both_begin()
    {
        var began = 0;
        Parallel.For(0, 8, _ =>
        {
            try
            {
                Log().Begin("tag", "d", _clock.GetUtcNow());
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
    public async Task The_assistant_sees_who_can_be_written_to()
    {
        await using var session = await StartAsync();
        var item = (await session.CallAsync("mail_list_accounts")).GetProperty("items")[0];
        Assert.Equal(["kari@example.com", "@example.org"], item.GetProperty("sendTo").EnumerateArray().Select(e => e.GetString()!));
        Assert.DoesNotContain("marker", item.ToString());
    }
}
