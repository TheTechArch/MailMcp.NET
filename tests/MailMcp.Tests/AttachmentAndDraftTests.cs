using System.Security.Cryptography;
using System.Text.Json;
using MailMcp.Accounts;
using MailMcp.Cli;
using MailMcp.Mail;
using MailMcp.Tools;
using MimeKit;

namespace MailMcp.Tests;

/// <summary>Saving attachments and drafts, through a real MCP client and the fake mail server.</summary>
public sealed class AttachmentAndDraftTests : IAsyncDisposable
{
    private readonly FakeImapServer _mail = new();
    private readonly string _root = Directory.CreateTempSubdirectory("mailmcp-test-").FullName;

    public AttachmentAndDraftTests() => _mail.Folders["Drafts"] = new FakeFolder("\\Drafts");

    private string Downloads => Path.Combine(_root, "downloads");
    private List<FakeMessage> Saved => _mail.Folders["Drafts"].Messages;

    public async ValueTask DisposeAsync()
    {
        GuardedTool.Limit = GuardedTool.DefaultLimit;
        await _mail.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private Account Account(Capability capabilities = Capability.Read | Capability.Download | Capability.Draft) => Session.AccountFor(_mail) with
    {
        Capabilities = capabilities, DownloadFolder = Downloads, DraftsFolder = "Drafts", DisplayName = "Rune Ø",
    };

    private Task<Session> StartAsync(Account? account = null) => Session.StartAsync([account ?? Account()], journalFolder: Path.Combine(_root, "journal"));

    private static string Attachment(string? name, byte[] content, string type = "application/octet-stream", string disposition = "attachment", string extra = "") =>
        $"--b\r\nContent-Type: {type}\r\nContent-Disposition: {disposition}{(name is null ? "" : $"; filename=\"{name}\"")}\r\n{extra}Content-Transfer-Encoding: base64\r\n\r\n{Convert.ToBase64String(content, Base64FormattingOptions.InsertLineBreaks)}\r\n";

    private void AddWith(uint uid, string parts, string folder = "INBOX") => _mail.Folders[folder].Messages.Add(new FakeMessage
    {
        Uid = uid,
        Raw = $"From: a@example.com\r\nSubject: s\r\nContent-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Type: text/plain\r\n\r\nhi\r\n{parts}--b--\r\n",
    });

    private void AddText(string headers, string body = "Original text") => _mail.Folders["INBOX"].Messages.Add(new FakeMessage
    {
        Uid = 1, Raw = $"{headers}Content-Type: text/plain; charset=utf-8\r\n\r\n{body}\r\n",
    });

    private static string Ref(Session session, uint uid = 1, string folder = "INBOX") => $"work.{session.Vault.Accounts[0].Tag}:{folder}:1000:{uid}";

    private static object Draft(string requestId = "request-1", string body = "Hello", string[]? to = null) =>
        new { requestId, kind = "new", account = "work", to = to ?? ["kari@example.com"], subject = "Blåbær", body };

    private static string Code(JsonElement answer) => answer.GetProperty("errors")[0].GetProperty("code").GetString()!;

    // Attachments

    [Fact]
    public async Task Saves_the_exact_bytes_with_our_own_name_and_the_internet_mark()
    {
        var content = RandomNumberGenerator.GetBytes(3_000_000);
        AddWith(1, Attachment("..\\..\\evil.pdf", content, "application/pdf"));
        await using var session = await StartAsync();

        var item = (await session.CallAsync("mail_save_attachments", new { refs = new[] { Ref(session) } })).GetProperty("items")[0];
        var path = item.GetProperty("path").GetString()!;

        Assert.Equal(Downloads, Path.GetDirectoryName(path));
        Assert.Matches(@"^\d{4}-\d\d-\d\d_1-2_[0-9a-f]{8}\.pdf$", Path.GetFileName(path));
        Assert.Equal(content, File.ReadAllBytes(path));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(content)), item.GetProperty("sha256").GetString());
        Assert.Contains("ZoneId=3", File.ReadAllText(path + ":Zone.Identifier"));
        Assert.Single(Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
        Assert.DoesNotContain("evil", path);

        var described = (await session.CallAsync("mail_read", new { refs = new[] { Ref(session) } })).GetProperty("items")[0].GetProperty("attachments")[0];
        Assert.InRange(described.GetProperty("approximateSize").GetInt64(), content.Length * 0.99, content.Length * 1.01);
    }

    [Fact]
    public async Task Repeating_reuses_the_file_and_never_overwrites_a_different_one()
    {
        AddWith(1, Attachment("a.pdf", [1, 2, 3]));
        await using var session = await StartAsync();
        var call = new { refs = new[] { Ref(session) } };

        var first = (await session.CallAsync("mail_save_attachments", call)).GetProperty("items")[0].GetProperty("path").GetString()!;
        var second = (await session.CallAsync("mail_save_attachments", call)).GetProperty("items")[0];
        Assert.Equal(first, second.GetProperty("path").GetString());
        Assert.True(second.GetProperty("alreadySaved").GetBoolean());

        File.WriteAllText(first, "my notes");
        var third = (await session.CallAsync("mail_save_attachments", call)).GetProperty("items")[0].GetProperty("path").GetString()!;
        Assert.NotEqual(first, third);
        Assert.Equal("my notes", File.ReadAllText(first));
    }

    [Fact]
    public async Task Same_number_in_two_folders_gives_two_files()
    {
        _mail.Folders["Other"] = new FakeFolder();
        AddWith(1, Attachment("a.pdf", [1]));
        AddWith(1, Attachment("a.pdf", [2]), "Other");
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_save_attachments", new { refs = new[] { Ref(session), Ref(session, folder: "Other") } });

        var paths = answer.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("path").GetString()!).ToList();
        Assert.Equal(2, paths.Distinct().Count());
        Assert.All(paths, p => Assert.Matches(@"_1-2_[0-9a-f]{8}\.pdf$", p));
    }

    [Fact]
    public async Task Embedded_images_are_left_out_unless_asked_for()
    {
        AddWith(1, Attachment("logo.png", [1], "image/png", "inline", "Content-Id: <logo>\r\n") + Attachment("a.pdf", [2]));
        await using var session = await StartAsync();

        var without = await session.CallAsync("mail_save_attachments", new { refs = new[] { Ref(session) } });
        var chosen = await session.CallAsync("mail_save_attachments", new { refs = new[] { Ref(session) }, parts = new[] { "2", "9" } });

        Assert.Equal(1, without.GetProperty("items").GetArrayLength());
        Assert.Equal(1, without.GetProperty("embeddedImagesLeftOut").GetInt32());
        Assert.EndsWith(".png", chosen.GetProperty("items")[0].GetProperty("path").GetString());
        Assert.Equal("invalid_argument", Code(chosen));
    }

    [Theory]
    [InlineData("ordinary attachment", "application/pdf", "attachment", "", 1, 0)]
    [InlineData("document with an embed ID", "application/pdf", "inline", "Content-Id: <x>\r\n", 1, 0)]
    [InlineData("photo without an embed ID", "image/jpeg", "inline", "", 1, 0)]
    [InlineData("embedded image", "image/jpeg", "inline", "Content-Id: <x>\r\n", 0, 1)]
    public async Task Search_counts_files_and_embedded_images_separately(string layout, string type, string disposition, string extra, int files, int images)
    {
        // As mail programs nest it: mixed, then related, then the text.
        var part = Attachment("file.dat", [1, 2, 3], type, disposition, extra);
        _mail.Folders["INBOX"].Messages.Add(new FakeMessage
        {
            Uid = 1,
            Raw = "From: a@example.com\r\nSubject: s\r\nContent-Type: multipart/mixed; boundary=o\r\n\r\n--o\r\nContent-Type: multipart/related; boundary=b\r\n\r\n"
                + $"--b\r\nContent-Type: text/html\r\n\r\n<p>{layout}</p>\r\n{part}--b--\r\n--o--\r\n",
        });
        await using var session = await StartAsync();

        var item = (await session.CallAsync("mail_search")).GetProperty("items")[0];
        var filtered = await session.CallAsync("mail_search", new { hasAttachments = true });

        Assert.Equal(files, item.GetProperty("attachmentCount").GetInt32());
        Assert.Equal(images, item.TryGetProperty("embeddedImageCount", out var count) ? count.GetInt32() : 0);
        Assert.Equal(files, filtered.GetProperty("items").GetArrayLength());
    }

    [Theory]
    [InlineData("run.exe")]
    [InlineData("run.EXE. ")]
    [InlineData("invoice.pdf.js")]
    [InlineData("run.exe:stream.pdf")]
    [InlineData("a.j\u200Bs")]
    [InlineData("x.lnk")]
    public void Programs_are_refused_by_name(string name) =>
        Assert.Equal("type_refused", Assert.Throws<MailError>(() => FileNames.SafeExtension(name, "application/pdf")).Code);

    [Theory]
    [InlineData("a.PDF", "x/y", "pdf")]
    [InlineData("CON", "image/png", "png")]
    [InlineData("a.html", "text/html", "bin")]
    [InlineData("a.p\u202Edf", "x/y", "pdf")]
    [InlineData(null, "message/rfc822", "eml")]
    public void Other_names_give_a_safe_extension(string? name, string type, string expected) =>
        Assert.Equal(expected, FileNames.SafeExtension(name, type));

    [Fact]
    public async Task Program_disguised_as_a_document_is_refused_and_leaves_nothing()
    {
        AddWith(1, Attachment("report.pdf", [.. "MZ"u8, 1, 2, 3], "application/pdf"));
        await using var session = await StartAsync();

        Assert.Equal("type_refused", await session.ErrorAsync("mail_save_attachments", new { refs = new[] { Ref(session) } }));
        Assert.Empty(Directory.GetFiles(Downloads));
    }

    [Fact]
    public async Task Too_large_file_is_refused_and_the_largest_allowed_one_is_saved()
    {
        AddWith(1, Attachment("a.zip", new byte[DownloadFile.MaxBytes]) + Attachment("b.zip", new byte[DownloadFile.MaxBytes + 1]));
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_save_attachments", new { refs = new[] { Ref(session) } });

        Assert.Equal(DownloadFile.MaxBytes, answer.GetProperty("items")[0].GetProperty("size").GetInt64());
        Assert.Equal("too_large", Code(answer));
        Assert.Single(Directory.GetFiles(Downloads));
    }

    [Fact]
    public async Task Many_attachments_stop_at_the_limit_and_the_rest_is_listed()
    {
        AddWith(1, string.Concat(Enumerable.Range(0, 35).Select(i => Attachment(new string('n', 100) + i + ".pdf", [(byte)i]))));
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_save_attachments", new { refs = new[] { Ref(session) } });

        Assert.Equal(30, answer.GetProperty("items").GetArrayLength());
        Assert.Equal(30, answer.GetProperty("remaining")[0].GetProperty("skip").GetInt32());
        Assert.True(answer.GetRawText().Length <= 16 * 1024, $"{answer.GetRawText().Length}");
    }

    [Fact]
    public async Task Every_one_of_many_attachments_can_be_saved()
    {
        AddWith(1, string.Concat(Enumerable.Range(0, 100).Select(i => Attachment($"{i}.pdf", [(byte)i, 1]))));
        await using var session = await StartAsync();
        var skip = 0;
        while (true)
        {
            var answer = await session.CallAsync("mail_save_attachments", new { refs = new[] { Ref(session) }, skip });
            if (!answer.TryGetProperty("remaining", out var remaining))
            {
                break;
            }

            Assert.True(remaining[0].GetProperty("skip").GetInt32() > skip);
            skip = remaining[0].GetProperty("skip").GetInt32();
        }

        Assert.Equal(100, Directory.GetFiles(Downloads).Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    [InlineData(1024 * 1024)]
    public async Task Incomplete_attachment_is_never_saved(int endsAt)
    {
        AddWith(1, Attachment("a.pdf", new byte[2_000_000]));
        _mail.ContentEndsAt = endsAt;
        await using var session = await StartAsync();

        Assert.Equal("incomplete", await session.ErrorAsync("mail_save_attachments", new { refs = new[] { Ref(session) } }));
        Assert.Empty(Directory.GetFiles(Downloads));
    }

    [Fact]
    public async Task Message_that_is_only_a_file_is_saved_without_its_headers()
    {
        _mail.Folders["INBOX"].Messages.Add(new FakeMessage
        {
            Uid = 1, Raw = "Subject: s\r\nContent-Type: application/pdf; name=a.pdf\r\nContent-Transfer-Encoding: base64\r\n\r\nQUJD\r\n",
        });
        await using var session = await StartAsync();

        var item = (await session.CallAsync("mail_save_attachments", new { refs = new[] { Ref(session) }, parts = new[] { "1" } })).GetProperty("items")[0];

        Assert.Equal("ABC", File.ReadAllText(item.GetProperty("path").GetString()!));
    }

    [Fact]
    public async Task Program_is_recognized_when_its_first_bytes_arrive_separately()
    {
        Directory.CreateDirectory(Downloads);
        await using var file = DownloadFile.Create(Downloads);
        file.Write("M"u8);
        Assert.Equal("type_refused", Assert.Throws<MailError>(() => file.Write("Z\x90"u8)).Code);
    }

    [Fact]
    public void Script_without_a_telling_name_is_refused_by_its_type() =>
        Assert.Equal("type_refused", Assert.Throws<MailError>(() => FileNames.SafeExtension("notes", "application/x-javascript")).Code);

    [Fact]
    public async Task Very_long_file_names_never_make_the_text_unreadable()
    {
        var name = string.Concat(Enumerable.Repeat("%F0%9F%9A%97", 200));
        AddWith(1, string.Concat(Enumerable.Range(0, 40).Select(i => Attachment("x", [1]).Replace("filename=\"x\"", $"filename*=utf-8''{name}.pdf"))));
        _mail.Utf8Structure = true;
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_read", new { refs = new[] { Ref(session) }, headers = true });

        Assert.Equal("hi", answer.GetProperty("items")[0].GetProperty("untrusted").GetProperty("body").GetString());
        Assert.Equal(40, answer.GetProperty("items")[0].GetProperty("attachmentTotal").GetInt32());
    }

    [Fact]
    public async Task Download_folder_replaced_by_a_link_is_refused()
    {
        var elsewhere = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        using (var link = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", ["/c", "mklink", "/J", Downloads, elsewhere]) { RedirectStandardOutput = true })!)
        {
            await link.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, link.ExitCode);
        }

        AddWith(1, Attachment("a.pdf", [1]));
        await using (var session = await StartAsync())
        {
            Assert.Equal("disk", await session.ErrorAsync("mail_save_attachments", new { refs = new[] { Ref(session) } }));
        }

        Assert.Empty(Directory.GetFiles(elsewhere));
        Directory.Delete(Downloads);
    }

    [Fact]
    public void Setup_refuses_unsuitable_download_folders()
    {
        Assert.NotNull(AccountCommands.FolderProblem("relative"));
        Assert.NotNull(AccountCommands.FolderProblem(Path.Combine(_root, "mailmcp.exe account allow work draft")));
        Assert.NotNull(AccountCommands.FolderProblem(@"\\server\share"));
        Assert.NotNull(AccountCommands.FolderProblem(UserFolder.Path + @"\sub"));
        Assert.Null(AccountCommands.FolderProblem(Path.Combine(_root, "new")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "new")));
    }

    // Permissions

    [Theory]
    [InlineData(Capability.Read, "mail_read")]
    [InlineData(Capability.Download, "mail_save_attachments")]
    [InlineData(Capability.Draft, "mail_create_draft")]
    public async Task Each_permission_gives_its_own_tools_only(Capability capability, string tool)
    {
        await using var session = await StartAsync(Account(capability));

        var names = (await session.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken)).Select(t => t.Name).ToList();

        Assert.Contains(tool, names);
        Assert.Equal(capability == Capability.Read ? 4 : 2, names.Count);
    }

    [Fact]
    public async Task Permission_taken_away_stops_a_running_session_before_any_connection()
    {
        await using var session = await StartAsync();
        session.Vault.Accounts[0] = session.Vault.Accounts[0] with { Capabilities = Capability.Read };

        Assert.Equal("not_permitted", await session.ErrorAsync("mail_create_draft", Draft()));
        Assert.Equal("not_permitted", await session.ErrorAsync("mail_create_draft", new { requestId = "request-2", kind = "reply", @ref = Ref(session), body = "x" }));
        Assert.Equal("not_permitted", await session.ErrorAsync("mail_save_attachments", new { refs = new[] { Ref(session) } }));
        Assert.Equal(0, _mail.Connections);
    }

    [Fact]
    public async Task Permission_taken_away_while_a_call_waits_stops_it()
    {
        await using var session = await StartAsync();
        _mail.Folders["INBOX"].Messages.Add(new FakeMessage { Uid = 1, Raw = "Subject: s\r\n\r\nx" });
        _mail.OnCommand = verb =>
        {
            if (verb == "UID SEARCH")
            {
                // The draft call is waiting for the connection by now.
                Thread.Sleep(500);
                session.Vault.Accounts[0] = session.Vault.Accounts[0] with { Capabilities = Capability.Read };
            }
        };

        var search = session.CallAsync("mail_search");
        await Task.Delay(200, TestContext.Current.CancellationToken);
        var draft = session.ErrorAsync("mail_create_draft", Draft());

        Assert.Equal("not_permitted", await draft);
        await search;
        Assert.Empty(Saved);
    }

    [Fact]
    public async Task Reply_also_needs_permission_to_read()
    {
        AddText("From: a@example.com\r\nSubject: s\r\n");
        await using var session = await StartAsync(Account(Capability.Draft));

        Assert.Equal("not_permitted", await session.ErrorAsync("mail_create_draft", new { requestId = "request-1", kind = "reply", @ref = Ref(session), body = "x" }));
        Assert.Empty(Saved);
    }

    // Drafts

    [Fact]
    public async Task New_draft_is_saved_with_the_right_content()
    {
        await using var session = await StartAsync();
        var body = "Hei!\n\n" + new string('ø', 500) + "\n.\nFrom here";

        var answer = await session.CallAsync("mail_create_draft", Draft(body: body, to: ["\"Li, Kari\" <kari@example.com>"]));

        var message = Assert.Single(Saved);
        var mime = message.Mime();
        Assert.Equal("Blåbær", mime.Subject);
        Assert.Equal(body, mime.TextBody!.ReplaceLineEndings("\n").TrimEnd('\n'));
        Assert.Equal("Rune Ø", mime.From.Mailboxes.Single().Name);
        Assert.Equal("Li, Kari", mime.To.Mailboxes.Single().Name);
        Assert.Contains("\\Draft", message.Flags);
        Assert.DoesNotContain(Environment.MachineName, message.Raw, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Ref(session, folder: "Drafts"), answer.GetProperty("ref").GetString());
        Assert.False(answer.GetProperty("repeated").GetBoolean());
    }

    [Fact]
    public async Task Repeated_request_gives_one_draft_also_after_a_restart()
    {
        var account = Account();
        await using (var session = await StartAsync(account))
        {
            await session.CallAsync("mail_create_draft", Draft());
            Assert.Equal("invalid_argument", await session.ErrorAsync("mail_create_draft", Draft(body: "Other")));
        }

        // Also when the user has deleted the draft in the meantime.
        Saved.Clear();
        await using (var session = await StartAsync(account))
        {
            Assert.True((await session.CallAsync("mail_create_draft", Draft())).GetProperty("repeated").GetBoolean());
        }

        Assert.Empty(Saved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lost_answer_never_gives_a_second_draft(bool reusedConnection)
    {
        await using var session = await StartAsync();
        if (reusedConnection)
        {
            await session.CallAsync("mail_search");
        }

        _mail.LoseAppendAnswer = true;
        var first = await session.RawAsync("mail_create_draft", Draft());
        var second = await session.CallAsync("mail_create_draft", Draft());

        Assert.Equal(!reusedConnection, first.IsError == true);
        Assert.Single(Saved);
        Assert.Equal(Ref(session, folder: "Drafts"), second.GetProperty("ref").GetString());
    }

    [Fact]
    public async Task Uncertain_draft_is_looked_for_but_never_saved_again()
    {
        await using var session = await StartAsync();
        _mail.DropOnceOn = "APPEND";

        Assert.Equal("unknown_outcome", await session.ErrorAsync("mail_create_draft", Draft()));
        Assert.Equal("unknown_outcome", await session.ErrorAsync("mail_create_draft", Draft()));
        Assert.Empty(Saved);

        await session.CallAsync("mail_create_draft", Draft("request-2"));
        Assert.Single(Saved);
    }

    [Fact]
    public async Task Draft_moved_by_the_user_before_the_retry_is_not_saved_again()
    {
        await using var session = await StartAsync();
        _mail.LoseAppendAnswer = true;
        await session.RawAsync("mail_create_draft", Draft());
        Assert.Single(Saved);
        Saved.Clear();

        Assert.Equal("unknown_outcome", await session.ErrorAsync("mail_create_draft", Draft()));
        Assert.Empty(Saved);
    }

    [Fact]
    public async Task Two_processes_recovering_the_same_draft_do_not_save_it_again()
    {
        var account = Account();
        await using var first = await StartAsync(account);
        await using var second = await StartAsync(account);
        _mail.DropOnceOn = "APPEND";
        await first.RawAsync("mail_create_draft", Draft());

        await Task.WhenAll(first.RawAsync("mail_create_draft", Draft()), second.RawAsync("mail_create_draft", Draft()));

        Assert.Empty(Saved);
    }

    [Fact]
    public async Task Recovery_uses_the_old_folder_and_the_exact_message_only()
    {
        _mail.Folders["New drafts"] = new FakeFolder();
        await using var session = await StartAsync();
        _mail.LoseAppendAnswer = true;
        await session.RawAsync("mail_create_draft", Draft());
        session.Vault.Accounts[0] = session.Vault.Accounts[0] with { DraftsFolder = "New drafts" };
        Saved.Add(new FakeMessage { Uid = 9, Raw = Saved[0].Raw.Replace("Message-Id: <", "Message-Id: <x") });

        var answer = await session.CallAsync("mail_create_draft", Draft());

        Assert.Equal(Ref(session, folder: "Drafts"), answer.GetProperty("ref").GetString());
        Assert.Empty(_mail.Folders["New drafts"].Messages);
    }

    [Fact]
    public async Task Failing_to_find_the_number_is_not_reported_as_a_failure_to_save()
    {
        _mail.ReportAppendedUid = false;
        await using var session = await StartAsync();
        _mail.DropOnceOn = "UID SEARCH";

        var answer = await session.CallAsync("mail_create_draft", Draft());

        Assert.False(answer.GetProperty("repeated").GetBoolean());
        Assert.False(answer.TryGetProperty("ref", out _));
        Assert.Single(Saved);
    }

    [Fact]
    public async Task Timeout_while_saving_is_reported_as_unknown()
    {
        await using var session = await StartAsync();
        await session.CallAsync("mail_search");
        GuardedTool.Limit = TimeSpan.FromSeconds(1);
        _mail.HangOn = "APPEND";

        Assert.Equal("unknown_outcome", await session.ErrorAsync("mail_create_draft", Draft()));
    }

    [Fact]
    public async Task Simultaneous_identical_requests_give_one_draft()
    {
        await using var session = await StartAsync();

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => session.RawAsync("mail_create_draft", Draft())));

        Assert.Single(Saved);
    }

    [Fact]
    public async Task Refused_draft_can_be_tried_again_and_reveals_no_server_text()
    {
        await using var session = await StartAsync();
        _mail.RefuseAppend = true;

        var refused = await session.RawAsync("mail_create_draft", Draft());
        Assert.Contains("draft_refused", JsonSerializer.Serialize(refused));
        Assert.DoesNotContain("marker", JsonSerializer.Serialize(refused) + session.Log);

        _mail.RefuseAppend = false;
        await session.CallAsync("mail_create_draft", Draft());
        Assert.Single(Saved);
    }

    [Fact]
    public async Task Server_that_does_not_report_the_number_still_gives_a_reference()
    {
        _mail.ReportAppendedUid = false;
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_create_draft", Draft());

        Assert.Equal(Ref(session, folder: "Drafts"), answer.GetProperty("ref").GetString());
    }

    [Fact]
    public async Task Reply_all_goes_to_the_right_people_in_the_same_conversation()
    {
        AddText("From: Kari <kari@example.com>\r\nReply-To: desk@example.com\r\nTo: Work <WORK@example.com>, Ola <ola@example.com>\r\nCc: desk@example.com, per@example.com\r\n"
            + "Subject: =?utf-8?q?Pris_p=C3=A5_bil?=\r\nMessage-ID: <m3@x>\r\nIn-Reply-To: <m2@x>\r\nReferences: <m1@x> <m2@x>\r\n");
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_create_draft",
            new { requestId = "request-1", kind = "reply_all", @ref = Ref(session), body = "Takk!", cc = new[] { "ny@example.com" } });

        var mime = Assert.Single(Saved).Mime();
        Assert.Equal(["desk@example.com"], mime.To.Mailboxes.Select(a => a.Address));
        Assert.Equal(["ola@example.com", "per@example.com", "ny@example.com"], mime.Cc.Mailboxes.Select(a => a.Address));
        Assert.Equal("Re: Pris på bil", mime.Subject);
        Assert.Equal("m3@x", mime.InReplyTo);
        Assert.Equal(["m1@x", "m2@x", "m3@x"], mime.References);
        Assert.StartsWith("Takk!", mime.TextBody);
        Assert.Contains("> Original text", mime.TextBody);
        Assert.Equal(2, answer.GetProperty("warnings").GetArrayLength());
    }

    [Fact]
    public async Task Reply_to_own_sent_message_goes_to_its_recipients()
    {
        _mail.Folders["Sent"] = new FakeFolder("\\Sent");
        _mail.Folders["Sent"].Messages.Add(new FakeMessage { Uid = 1, Raw = "From: work@example.com\r\nTo: kari@example.com\r\nSubject: Re: s\r\nMessage-ID: <m@x>\r\n" + "Content-Type: text/plain\r\n\r\nOriginal text\r\n" });
        await using var session = await StartAsync();

        await session.CallAsync("mail_create_draft", new { requestId = "request-1", kind = "reply", @ref = Ref(session, folder: "Sent"), body = "Reminder", quoteOriginal = false });

        var mime = Assert.Single(Saved).Mime();
        Assert.Equal(["kari@example.com"], mime.To.Mailboxes.Select(a => a.Address));
        Assert.Equal("Re: s", mime.Subject);
        Assert.DoesNotContain("Original", mime.TextBody);
    }

    [Fact]
    public async Task Forged_own_address_cannot_choose_the_recipients()
    {
        AddText("From: work@example.com\r\nReply-To: kari@example.com\r\nTo: evil@evil.example\r\nSubject: s\r\n");
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_create_draft", new { requestId = "request-1", kind = "reply", @ref = Ref(session), body = "x" });

        Assert.Equal(["kari@example.com"], Assert.Single(Saved).Mime().To.Mailboxes.Select(a => a.Address));
        Assert.Contains("forged", answer.GetProperty("warnings")[0].GetString());
        Assert.Equal(2, answer.GetProperty("warnings").GetArrayLength());
    }

    [Fact]
    public async Task Long_names_never_hide_an_address()
    {
        var people = string.Join(", ", Enumerable.Range(0, 49).Select(i => $"\"{new string('n', 200)}\" <{i}{new string('a', 60)}@{new string('b', 60)}.example>"));
        AddText($"From: \"{new string('n', 300)}\" <evil@evil.example>\r\nTo: {people}\r\nSubject: s\r\n");
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_create_draft", new { requestId = "request-1", kind = "reply_all", @ref = Ref(session), body = "x" });

        var mime = Assert.Single(Saved).Mime();
        var shown = new[] { "to", "cc" }.SelectMany(f => answer.GetProperty("untrusted").GetProperty(f).EnumerateArray()).Select(a => a.GetProperty("address").GetString());
        Assert.Equal(mime.To.Mailboxes.Concat(mime.Cc.Mailboxes).Select(a => a.Address), shown);
        Assert.True(answer.GetRawText().Length <= 16 * 1024, $"{answer.GetRawText().Length}");
    }

    [Fact]
    public async Task Simple_message_gives_its_text_without_headers()
    {
        AddText("Received: from secret.internal\r\nFrom: kari@example.com\r\nBcc: hidden@example.com\r\nSubject: s\r\n");
        await using var session = await StartAsync();

        var read = await session.CallAsync("mail_read", new { refs = new[] { Ref(session) } });
        await session.CallAsync("mail_create_draft", new { requestId = "request-1", kind = "reply", @ref = Ref(session), body = "x" });

        Assert.Equal("Original text", read.GetProperty("items")[0].GetProperty("untrusted").GetProperty("body").GetString());
        Assert.DoesNotContain("secret.internal", Assert.Single(Saved).Mime().TextBody);
    }

    [Fact]
    public async Task Display_name_cannot_add_recipients_or_headers()
    {
        // Decoded, the name reads: evil@evil.example, x
        AddText("From: =?utf-8?q?evil=40evil=2Eexample=2C_x?= <kari@example.com>\r\nTo: =?utf-8?q?a=0D=0ABcc=3A_evil=40evil=2Eexample?= <ola@example.com>\r\n"
            + "Subject: =?utf-8?q?s=0D=0ABcc=3A_evil=40evil=2Eexample?=\r\n");
        await using var session = await StartAsync();

        await session.CallAsync("mail_create_draft", new { requestId = "request-1", kind = "reply_all", @ref = Ref(session), body = "x" });

        var mime = Assert.Single(Saved).Mime();
        Assert.Equal(["kari@example.com"], mime.To.Mailboxes.Select(a => a.Address));
        Assert.Equal(["ola@example.com"], mime.Cc.Mailboxes.Select(a => a.Address));
        Assert.Empty(mime.Bcc);
        Assert.DoesNotContain(mime.Headers, h => h.Field.Equals("Bcc", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("kari")]
    [InlineData("kari@example.com, ola@example.com")]
    [InlineData("kari@example.com\r\nBcc: ola@example.com")]
    [InlineData("\"a\u202Eb\" <kari@example.com>")]
    [InlineData("team: kari@example.com;")]
    [InlineData("")]
    public async Task Unclear_recipients_are_refused(string recipient)
    {
        await using var session = await StartAsync();

        Assert.Equal("invalid_address", await session.ErrorAsync("mail_create_draft", Draft(to: [recipient])));
        Assert.Empty(Saved);
    }

    [Fact]
    public async Task Missing_drafts_folder_is_explained()
    {
        await using var session = await StartAsync(Account() with { DraftsFolder = "Gone" });
        Assert.Equal("no_drafts_folder", await session.ErrorAsync("mail_create_draft", Draft()));
    }

    [Fact]
    public async Task Journal_and_log_hold_no_mail_content()
    {
        await using var session = await StartAsync();
        await session.CallAsync("mail_create_draft", Draft(body: "body-marker", to: ["kari-marker@example.com"]));

        var journal = File.ReadAllText(Path.Combine(_root, "journal", "drafts.json"));
        Assert.DoesNotContain("marker", journal + session.Log);
        Assert.DoesNotContain("Bl", journal.Replace("\"Account", ""));
    }

    [Fact]
    public async Task Only_reading_commands_and_append_reach_the_mail_server()
    {
        AddWith(1, Attachment("a.pdf", [1]));
        await using var session = await StartAsync();
        await session.CallAsync("mail_save_attachments", new { refs = new[] { Ref(session) } });
        await session.CallAsync("mail_create_draft", new { requestId = "request-1", kind = "reply", @ref = Ref(session), body = "x" });

        string[] allowed = ["CAPABILITY", "AUTHENTICATE", "NAMESPACE", "LIST", "EXAMINE", "UID SEARCH", "UID FETCH", "UNSELECT", "CLOSE", "NOOP", "ID", "ENABLE", "APPEND"];
        Assert.All(_mail.Commands, c => Assert.Contains(allowed, a => c == a || c.StartsWith(a + " ")));
        Assert.DoesNotContain(_mail.Commands, c => c.Contains("BODY["));
    }
}

public sealed class SavedAccountTests
{
    [Fact]
    public void Answer_about_one_permission_leaves_the_other_settings_alone()
    {
        var old = JsonSerializer.Deserialize<Account>("""{"Alias":"work","Tag":"abc234","Address":"a@example.com","Host":"h","Port":993,"Tls":0,"UserName":"a","Password":"p","Capabilities":1,"DraftsFolder":"Old"}""")!;
        var saved = old with { DraftsFolder = "New", Capabilities = Capability.Read | Capability.Draft };

        var merged = AccountCommands.Merge(saved, old with { DownloadFolder = "D" }, Capability.Download);

        Assert.Equal(("New", "D", (Capability)7), (merged.DraftsFolder, merged.DownloadFolder, merged.Capabilities));
    }

    [Fact]
    public void Account_saved_by_the_first_version_can_still_be_read()
    {
        const string old = """{"Alias":"work","Tag":"abc234","Address":"a@example.com","Host":"h","Port":993,"Tls":0,"UserName":"a","Password":"p","Capabilities":1}""";

        var account = JsonSerializer.Deserialize<Account>(old)!;

        Assert.Equal(Capability.Read, account.Capabilities);
        Assert.Null(account.DownloadFolder);
    }
}
