using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using MailMcp.Accounts;
using MailMcp.Cli;
using MailMcp.Mail;
using MailMcp.Tools;
using MimeKit;

namespace MailMcp.Tests;

/// <summary>Attaching files from this computer, and forwarding, through a real MCP client and the fake mail server.</summary>
public sealed class OutboxAndForwardTests : IAsyncDisposable
{
    private const Capability All = Capability.Read | Capability.Download | Capability.Draft | Capability.Attach;

    private readonly FakeImapServer _mail = new();
    private readonly string _root;
    private readonly string _outbox;

    public OutboxAndForwardTests()
    {
        _mail.Folders["Drafts"] = new FakeFolder("\\Drafts");
        _root = Outbox.RealPath(Directory.CreateTempSubdirectory("mailmcp-test-").FullName)!;
        _outbox = Directory.CreateDirectory(Path.Combine(_root, "outbox")).FullName;
        Put("prisliste æøå.pdf", "price list");
        File.WriteAllText(Path.Combine(_root, "secret.txt"), "secret-marker");
    }

    private List<FakeMessage> Saved => _mail.Folders["Drafts"].Messages;

    public async ValueTask DisposeAsync()
    {
        GuardedTool.Limit = GuardedTool.DefaultLimit;
        await _mail.DisposeAsync();
        if (new DirectoryInfo(_outbox).LinkTarget is not null)
        {
            Directory.Delete(_outbox);
        }

        Directory.Delete(_root, recursive: true);
    }

    private void Put(string name, string content) => File.WriteAllText(Path.Combine(_outbox, name), content);

    private Account Account(Capability capabilities = All) => Session.AccountFor(_mail) with
    {
        Capabilities = capabilities, DownloadFolder = Path.Combine(_root, "downloads"), DraftsFolder = "Drafts", OutboxFolder = _outbox,
    };

    private Task<Session> StartAsync(Account? account = null, params Account[] others) =>
        Session.StartAsync([account ?? Account(), .. others], journalFolder: Path.Combine(_root, "journal"));

    private static string Ref(Session session) => $"work.{session.Vault.Accounts[0].Tag}:INBOX:1000:1";

    private static object New(params string[] attachments) =>
        new { requestId = "request-1", kind = "new", account = "work", to = new[] { "kari@example.com" }, subject = "s", body = "Hello", attachments };

    private static object Forward(Session session, bool files = false, bool text = true, string body = "See below", string[]? attachments = null) => new
    {
        requestId = "request-1", kind = "forward", @ref = Ref(session), to = new[] { "ola@example.com" }, body,
        quoteOriginal = text, includeOriginalAttachments = files, attachments = attachments ?? [],
    };

    private static string Part(string headers, byte[] content) =>
        $"--b\r\n{headers}\r\nContent-Transfer-Encoding: base64\r\n\r\n{Convert.ToBase64String(content, Base64FormattingOptions.InsertLineBreaks)}\r\n";

    private static string File_(string name, byte[] content, string type = "application/pdf") =>
        Part($"Content-Type: {type}\r\nContent-Disposition: attachment; filename=\"{name}\"", content);

    private void AddOriginal(string parts = "", string text = "Original text") => _mail.Folders["INBOX"].Messages.Add(new FakeMessage
    {
        Uid = 1,
        Raw = "Date: Mon, 7 Dec 2026 23:30:00 -0500\r\nFrom: Kari <kari@example.com>\r\nTo: work@example.com\r\nCc: per@example.com\r\nSubject: Prices\r\nMessage-ID: <orig@example.com>\r\nReferences: <first@example.com>\r\n"
            + $"Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n{text}\r\n{parts}--b--\r\n",
    });

    private MimeMessage Draft() => Assert.Single(Saved).Mime();

    private static byte[] Bytes(MimeEntity part)
    {
        using var content = new MemoryStream();
        ((MimePart)part).Content!.DecodeTo(content);
        return content.ToArray();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string link, string target, nint security);

    private static void Junction(string link, string target)
    {
        using var run = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { RedirectStandardOutput = true, CreateNoWindow = true })!;
        run.WaitForExit();
        Assert.Equal(0, run.ExitCode);
    }

    // Files from this computer

    [Fact]
    public async Task Files_in_the_folder_are_attached_unchanged()
    {
        var large = new byte[3_000_000];
        new Random(1).NextBytes(large);
        File.WriteAllBytes(Path.Combine(_outbox, "photo.jpg"), large);
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_create_draft", New("PRISLISTE ÆØÅ.pdf", "photo.jpg"));

        var files = Draft().Attachments.Cast<MimePart>().ToList();
        Assert.Equal(["prisliste æøå.pdf", "photo.jpg"], files.Select(f => f.FileName));
        Assert.Equal(["application/pdf", "image/jpeg"], files.Select(f => f.ContentType.MimeType));
        Assert.Equal("price list", Encoding.UTF8.GetString(Bytes(files[0])));
        Assert.Equal(large, Bytes(files[1]));
        Assert.Equal("Hello", Draft().TextBody!.Trim());
        var listed = answer.GetProperty("untrusted").GetProperty("attachments");
        Assert.Equal(("photo.jpg", 3_000_000), (listed[1].GetProperty("name").GetString(), listed[1].GetProperty("size").GetInt32()));
    }

    [Fact]
    public async Task Nothing_outside_the_folder_can_be_attached()
    {
        Directory.CreateDirectory(Path.Combine(_outbox, "sub"));
        File.WriteAllText(Path.Combine(_outbox, "sub", "inner.txt"), "x");
        await using var session = await StartAsync();

        string[] names =
        [
            "..\\secret.txt", "../secret.txt", Path.Combine(_root, "secret.txt"), "sub\\inner.txt", "sub/inner.txt", "sub", ".", "..", "*", "*.pdf", "missing.pdf",
            "prisliste æøå.pdf:Zone.Identifier", "prisliste æøå.pdf::$DATA", "prisliste æøå.pdf.", "prisliste æøå.pdf ", "NUL", "CON", "\\\\localhost\\c$\\Windows\\win.ini",
            "\\\\?\\" + Path.Combine(_root, "secret.txt"), "a\0b",
        ];
        foreach (var name in names)
        {
            Assert.Equal("attachment_not_in_outbox", await session.ErrorAsync("mail_create_draft", New(name)));
        }

        Assert.Empty(Saved);
        Assert.DoesNotContain("APPEND", _mail.Commands);
    }

    [Fact]
    public async Task Hard_link_to_a_file_elsewhere_is_refused()
    {
        Assert.True(CreateHardLinkW(Path.Combine(_outbox, "innocent.txt"), Path.Combine(_root, "secret.txt"), 0));
        await using var session = await StartAsync();

        Assert.Equal("attachment_not_in_outbox", await session.ErrorAsync("mail_create_draft", New("innocent.txt")));
        Assert.Empty(Saved);
    }

    [Fact]
    public async Task Symbolic_link_to_a_file_elsewhere_is_refused()
    {
        try
        {
            File.CreateSymbolicLink(Path.Combine(_outbox, "innocent.txt"), Path.Combine(_root, "secret.txt"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Windows lets only administrators and developers make symbolic links.");
        }

        await using var session = await StartAsync();

        Assert.Equal("attachment_not_in_outbox", await session.ErrorAsync("mail_create_draft", New("innocent.txt")));
        Assert.Empty(Saved);
    }

    [Fact]
    public async Task Folder_replaced_by_a_link_is_refused()
    {
        var secrets = Directory.CreateDirectory(Path.Combine(_root, "secrets")).FullName;
        File.WriteAllText(Path.Combine(secrets, "key.txt"), "secret-marker");
        await using var session = await StartAsync();
        Directory.Delete(_outbox, recursive: true);
        Junction(_outbox, secrets);

        Assert.Equal("outbox_unusable", await session.ErrorAsync("mail_create_draft", New("key.txt")));
        Assert.Empty(Saved);
    }

    [Theory]
    [InlineData("outbox")]
    [InlineData("outbox\\sub")]
    [InlineData(".")]
    public async Task Folder_shared_with_downloads_of_any_account_is_refused(string downloads)
    {
        var other = Account(Capability.Read) with { Alias = "other", Tag = "other2", OutboxFolder = null, DownloadFolder = Path.GetFullPath(Path.Combine(_root, downloads)) };
        await using var session = await StartAsync(Account() with { DownloadFolder = null }, other);

        Assert.Equal("outbox_unusable", await session.ErrorAsync("mail_create_draft", New("prisliste æøå.pdf")));
        Assert.Empty(Saved);
    }

    [Fact]
    public async Task Attaching_needs_its_own_permission_and_can_be_taken_away()
    {
        await using var session = await StartAsync();
        session.Vault.Accounts[0] = session.Vault.Accounts[0] with { Capabilities = All & ~Capability.Attach };

        Assert.Equal("not_permitted", await session.ErrorAsync("mail_create_draft", New("prisliste æøå.pdf")));
        Assert.Empty(Saved);
        var listed = (await session.CallAsync("mail_list_accounts")).GetProperty("items")[0];
        Assert.False(listed.TryGetProperty("attachFrom", out var folder) && folder.ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task Too_many_bytes_together_are_refused()
    {
        foreach (var name in new[] { "a.bin", "b.bin" })
        {
            using var file = File.Create(Path.Combine(_outbox, name));
            file.SetLength(Outbox.MaxBytes / 2 + 1);
        }

        await using var session = await StartAsync();

        Assert.Equal("too_large", await session.ErrorAsync("mail_create_draft", New("a.bin", "b.bin")));
        Assert.Empty(Saved);
    }

    [Fact]
    public async Task File_open_for_writing_is_refused_with_advice()
    {
        using var open = new FileStream(Path.Combine(_outbox, "open.txt"), FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        await using var session = await StartAsync();

        Assert.Equal("attachment_unreadable", await session.ErrorAsync("mail_create_draft", New("open.txt")));
    }

    [Fact]
    public async Task Repeating_with_files_gives_one_draft_and_other_files_need_a_new_request()
    {
        Put("b.txt", "b");
        await using var session = await StartAsync();
        await session.CallAsync("mail_create_draft", New("b.txt"));
        File.Delete(Path.Combine(_outbox, "b.txt"));

        Assert.True((await session.CallAsync("mail_create_draft", New("b.txt"))).GetProperty("repeated").GetBoolean());
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_create_draft", New("prisliste æøå.pdf")));
        Assert.Single(Saved);
    }

    [Fact]
    public async Task Only_drafts_with_files_may_take_longer()
    {
        GuardedTool.Limit = TimeSpan.FromSeconds(1);
        await using var session = await StartAsync();
        _mail.OnCommand = verb =>
        {
            if (verb == "APPEND")
            {
                Thread.Sleep(1500);
            }
        };

        await session.CallAsync("mail_create_draft", New("prisliste æøå.pdf"));
        Assert.Single(Saved);

        // An empty list is not a file.
        Assert.Equal("unknown_outcome", await session.ErrorAsync("mail_create_draft",
            new { requestId = "request-2", kind = "new", account = "work", to = new[] { "kari@example.com" }, subject = "s", body = "x", attachments = Array.Empty<string>(), includeOriginalAttachments = false }));
    }

    [Fact]
    public async Task Long_file_names_never_make_the_answer_too_long()
    {
        var names = Enumerable.Range(10, 20).Select(i => string.Concat(Enumerable.Repeat("😀", 70)) + i + ".txt").ToArray();
        foreach (var name in names)
        {
            Put(name, "x");
        }

        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_create_draft", New(names));

        Assert.True(Encoding.UTF8.GetByteCount(answer.GetRawText()) <= Answer.MaxBytes);
        Assert.Equal(20, answer.GetProperty("attachmentCount").GetInt32());
        Assert.Equal(20, Draft().Attachments.Count());
    }

    [Fact]
    public async Task Drafts_with_files_wait_for_each_other_and_all_are_saved()
    {
        await using var session = await StartAsync();
        await Task.WhenAll(Enumerable.Range(1, 5).Select(i => session.CallAsync("mail_create_draft",
            new { requestId = $"request-{i}", kind = "new", account = "work", to = new[] { "kari@example.com" }, subject = "s", body = "x", attachments = new[] { "prisliste æøå.pdf" } })));
        Assert.Equal(5, Saved.Count);
    }

    [Fact]
    public void Requests_without_files_keep_the_hash_of_earlier_versions()
    {
        var json = JsonSerializer.Serialize(new DraftRequest { RequestId = "request-1", Kind = DraftKind.Reply, Body = "x" });
        Assert.DoesNotContain("ttachments", json);
    }

    // Setup

    [Fact]
    public void Setup_refuses_folders_that_hold_more_than_files_to_send()
    {
        var account = Account() with { OutboxFolder = null };
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.NotNull(Outbox.OverlapProblem(profile, account, [account]));
        Assert.NotNull(Outbox.OverlapProblem(Path.GetPathRoot(profile)!, account, [account]));
        Assert.NotNull(Outbox.OverlapProblem(Path.Combine(_root, "downloads", "x"), account, [account]));
        Assert.NotNull(Outbox.OverlapProblem(_outbox, account, [account, Account() with { Alias = "other", Tag = "other2" }]));
        Assert.Null(Outbox.OverlapProblem(_outbox, account, [account]));
        Junction(Path.Combine(_root, "link"), _outbox);
        Assert.NotNull(Outbox.OverlapProblem(_outbox, account, [account with { DownloadFolder = Path.Combine(_root, "link", "not yet there") }]));
        Directory.Delete(Path.Combine(_root, "link"));
        Assert.Null(Outbox.OverlapProblem(_outbox + "2", Account(), [Account() with { DownloadFolder = null }]));
    }

    [Theory]
    [InlineData("//server/share/x")]
    [InlineData("/\\server/share/x")]
    [InlineData("\\\\?\\C:\\x")]
    public void Network_folders_are_refused_however_they_are_written(string folder) => Assert.NotNull(AccountCommands.PathProblem(folder));

    [Fact]
    public void Folder_taken_meanwhile_is_not_saved()
    {
        var mine = Account();
        var other = Account(Capability.Read) with { Alias = "other", Tag = "other2", OutboxFolder = null, DownloadFolder = _outbox };

        Assert.Throws<MailError>(() => AccountCommands.CheckedTogether([mine, other], mine.Tag, Capability.Attach));
        Assert.Throws<MailError>(() => AccountCommands.CheckedTogether([mine, other], other.Tag, Capability.Download));
        Assert.Throws<MailError>(() => AccountCommands.CheckedTogether([mine with { Capabilities = Capability.Attach }], mine.Tag, Capability.Attach));
        Assert.Single(AccountCommands.CheckedTogether([mine], mine.Tag, Capability.Attach));
    }

    [Fact]
    public void Taking_the_permission_away_frees_the_folder()
    {
        var account = AccountCommands.Without(Account(), Capability.Attach);
        Assert.Equal((null, All & ~Capability.Attach), (account.OutboxFolder, account.Capabilities));
        Assert.Equal(_outbox, AccountCommands.Without(Account(), Capability.Download).OutboxFolder);
    }

    // Forwarding

    [Fact]
    public async Task Forward_has_the_original_text_and_only_the_given_recipients()
    {
        AddOriginal(File_("a.pdf", [1, 2, 3]));
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_create_draft", Forward(session));

        var draft = Draft();
        Assert.Equal("Fwd: Prices", draft.Subject);
        Assert.Equal("ola@example.com", Assert.Single(draft.To.Mailboxes).Address);
        Assert.Empty(draft.Cc);
        var text = draft.TextBody!.ReplaceLineEndings("\n");
        Assert.StartsWith("See below\n\n---\nFrom: \"Kari\" <kari@example.com>\nDate: 2026-12-07 23:30 -05:00\nSubject: ", text);
        Assert.Contains("\nSubject: Prices\nTo: work@example.com\nCc: per@example.com\n\nOriginal text", text);
        Assert.Equal(["first@example.com", "orig@example.com"], draft.References);
        Assert.Null(draft.InReplyTo);
        Assert.Empty(draft.Attachments);
        Assert.Contains("1 attachments that are not in the draft", answer.GetProperty("warnings")[0].GetString());
    }

    [Fact]
    public async Task Forward_includes_the_original_attachments_when_asked()
    {
        var pdf = new byte[2_500_000];
        new Random(2).NextBytes(pdf);
        pdf[0] = 1;
        AddOriginal(File_("a.pdf", pdf) + File_("../x/rep‮ort.pdf", [5]) + File_("tool.exe", [1]) + File_("hidden.pdf", [.. "MZ"u8, 1])
            + Part("Content-Type: image/png\r\nContent-ID: <logo>\r\nContent-Disposition: inline", [9]));
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_create_draft", Forward(session, files: true, text: false, body: "", attachments: ["prisliste æøå.pdf"]));

        var files = Draft().Attachments.Cast<MimePart>().ToList();
        Assert.Equal(3, files.Count);
        Assert.Equal(pdf, Bytes(files[1]));
        Assert.DoesNotContain(files, f => f.FileName!.Any(c => c is '/' or '\\' or '‮'));
        Assert.DoesNotContain("Original text", Draft().TextBody);
        var warnings = string.Join(" ", answer.GetProperty("warnings").EnumerateArray());
        Assert.Contains("2 attachments of the original are programs", warnings);
        Assert.Contains("1 images embedded", warnings);
        Assert.Equal(["folder", "original email", "original email"],
            answer.GetProperty("untrusted").GetProperty("attachments").EnumerateArray().Select(a => a.GetProperty("from").GetString()));
        Assert.False(Directory.Exists(Path.Combine(_root, "downloads")));
    }

    [Fact]
    public async Task Forwarding_earlier_messages_gives_a_warning()
    {
        AddOriginal(text: "Yes.\r\n\r\nOn 1 December 2026 Per wrote:\r\n> Confidential question\r\n> second line");
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_create_draft", Forward(session));

        Assert.Contains("> Confidential question", Draft().TextBody);
        Assert.Contains("earlier messages", answer.GetProperty("warnings")[0].GetString());
    }

    [Theory]
    [InlineData("> Confidential question\r\n> second line")]
    [InlineData("Yes.\r\n\r\nFra: Per <per@example.com>\r\nSendt: 1. desember\r\n\r\nConfidential question")]
    public async Task Other_styles_of_earlier_messages_give_a_warning_too(string text)
    {
        AddOriginal(text: text);
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_create_draft", Forward(session));

        Assert.Contains("earlier messages", answer.GetProperty("warnings")[0].GetString());
    }

    [Fact]
    public async Task Hidden_character_cannot_disguise_a_script()
    {
        _mail.Utf8Structure = true;
        AddOriginal(Part("Content-Type: application/pdf\r\nContent-Disposition: attachment; filename*=utf-8''invoice.j%E2%80%8Bs", [1]));
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_create_draft", Forward(session, files: true));

        Assert.Empty(Draft().Attachments);
        Assert.Contains("1 attachments of the original are programs", answer.GetProperty("warnings")[0].GetString());
    }

    [Fact]
    public async Task Type_comes_from_the_checked_name_and_text_keeps_its_letters()
    {
        AddOriginal(File_("doc.pdf", [1], "application/x-javascript")
            + Part("Content-Type: text/plain; charset=iso-8859-1\r\nContent-Disposition: attachment; filename=\"a.txt\"", [0xE6, 0xF8]));
        await using var session = await StartAsync();

        await session.CallAsync("mail_create_draft", Forward(session, files: true));

        var files = Draft().Attachments.Cast<MimePart>().ToList();
        Assert.Equal("application/pdf", files[0].ContentType.MimeType);
        Assert.Equal("æø", ((TextPart)files[1]).Text);
        Assert.Equal("iso-8859-1", files[1].ContentType.Charset);
    }

    [Theory]
    [InlineData(Capability.Read)]
    [InlineData(Capability.Draft)]
    [InlineData(Capability.Attach)]
    public async Task Permission_withdrawn_while_the_original_is_read_stops_the_draft(Capability withdrawn)
    {
        AddOriginal();
        await using var session = await StartAsync();
        _mail.OnCommand = verb =>
        {
            if (verb == "UID FETCH" && _mail.Commands.Last().Contains("BODY.PEEK[1]"))
            {
                session.Vault.Accounts[0] = session.Vault.Accounts[0] with { Capabilities = All & ~withdrawn };
            }
        };

        Assert.Equal("not_permitted", await session.ErrorAsync("mail_create_draft", Forward(session, attachments: ["prisliste æøå.pdf"])));
        Assert.Empty(Saved);

        // Nothing was reserved, so the same request works once it is allowed again.
        _mail.OnCommand = null;
        session.Vault.Accounts[0] = session.Vault.Accounts[0] with { Capabilities = All };
        Assert.False((await session.CallAsync("mail_create_draft", Forward(session, attachments: ["prisliste æøå.pdf"]))).GetProperty("repeated").GetBoolean());
    }

    [Fact]
    public async Task Permission_withdrawn_while_connecting_stops_the_draft()
    {
        await using var session = await StartAsync();
        _mail.OnCommand = verb =>
        {
            if (verb == "AUTHENTICATE")
            {
                session.Vault.Accounts[0] = session.Vault.Accounts[0] with { Capabilities = Capability.Read };
            }
        };

        Assert.Equal("not_permitted", await session.ErrorAsync("mail_create_draft", New()));
        Assert.Empty(Saved);
    }

    [Fact]
    public async Task Limit_on_files_counts_both_kinds_but_not_programs()
    {
        AddOriginal(string.Concat(Enumerable.Range(0, 20).Select(i => File_($"o{i}.pdf", [1]))) + File_("tool.exe", new byte[30_000]));
        await using var session = await StartAsync();

        Assert.Equal("too_large", await session.ErrorAsync("mail_create_draft", Forward(session, files: true, attachments: ["prisliste æøå.pdf"])));
        await session.CallAsync("mail_create_draft", Forward(session, files: true));
        Assert.Equal(20, Draft().Attachments.Count());
    }

    [Fact]
    public async Task Forward_with_nothing_in_it_is_refused()
    {
        AddOriginal(File_("tool.exe", [1]));
        await using var session = await StartAsync();

        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_create_draft", Forward(session, files: true, text: false, body: "")));
        Assert.Empty(Saved);
    }

    [Fact]
    public async Task Lost_answer_gives_one_draft_and_the_same_warnings_again()
    {
        AddOriginal(File_("tool-marker.exe", [1]) + File_("a.pdf", [1]));
        await using var session = await StartAsync();

        _mail.LoseAppendAnswer = true;
        await session.RawAsync("mail_create_draft", Forward(session, files: true));
        var answer = await session.CallAsync("mail_create_draft", Forward(session, files: true));

        Assert.Single(Saved);
        Assert.True(answer.GetProperty("repeated").GetBoolean());
        Assert.Contains("programs", answer.GetProperty("warnings")[0].GetString());
        Assert.Equal(1, answer.GetProperty("attachmentCount").GetInt32());
        Assert.DoesNotContain("marker", File.ReadAllText(Path.Combine(_root, "journal", "drafts.json")));
    }

    [Fact]
    public async Task Email_with_too_many_parts_gives_a_warning()
    {
        AddOriginal(string.Concat(Enumerable.Range(0, 510).Select(i => Part("Content-Type: image/png\r\nContent-ID: <x>", [1]))));
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_create_draft", Forward(session));

        Assert.Contains("so many parts", answer.GetProperty("warnings")[0].GetString());
    }

    [Fact]
    public async Task Forward_needs_permission_to_read_but_none_for_files_on_this_computer()
    {
        AddOriginal(File_("a.pdf", [1]));
        await using var session = await StartAsync(Account(Capability.Draft));
        Assert.Equal("not_permitted", await session.ErrorAsync("mail_create_draft", Forward(session, files: true)));
        session.Vault.Accounts[0] = session.Vault.Accounts[0] with { Capabilities = Capability.Draft | Capability.Read };

        await session.CallAsync("mail_create_draft", Forward(session, files: true));

        Assert.Single(Draft().Attachments);
    }

    [Fact]
    public async Task Incomplete_or_too_large_original_attachments_give_no_draft()
    {
        AddOriginal(File_("a.pdf", new byte[300_000]));
        await using var session = await StartAsync();
        _mail.ContentEndsAt = 1000;
        Assert.Equal("incomplete", await session.ErrorAsync("mail_create_draft", Forward(session, files: true)));
        _mail.ContentEndsAt = null;
        using (var file = File.Create(Path.Combine(_outbox, "big.bin")))
        {
            file.SetLength(Outbox.MaxBytes - 1000);
        }

        Assert.Equal("too_large", await session.ErrorAsync("mail_create_draft", Forward(session, files: true, attachments: ["big.bin"])));
        Assert.Empty(Saved);
    }

    [Fact]
    public async Task Arguments_that_make_no_sense_together_are_refused()
    {
        AddOriginal();
        await using var session = await StartAsync();

        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_create_draft", Forward(session, text: false)));
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_create_draft",
            new { requestId = "request-1", kind = "reply", @ref = Ref(session), body = "x", includeOriginalAttachments = true }));
        Assert.Equal("invalid_address", await session.ErrorAsync("mail_create_draft", new { requestId = "request-1", kind = "forward", @ref = Ref(session), body = "x" }));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(" .. ", null)]
    [InlineData("a\r\nX-Bad: 1.pdf", "a X-Bad_ 1.pdf")]
    public void Names_from_senders_are_made_harmless(string? name, string? expected) => Assert.Equal(expected, FileNames.ForRecipient(name));

    [Fact]
    public void Long_names_keep_their_ending()
    {
        var name = FileNames.ForRecipient(string.Concat(Enumerable.Repeat("😀", 200)) + ".pdf")!;
        Assert.True(name.Length <= 150);
        Assert.EndsWith(".pdf", name);
        Assert.Equal(name, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(name)));
    }
}
