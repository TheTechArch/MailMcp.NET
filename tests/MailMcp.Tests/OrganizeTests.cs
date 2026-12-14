using System.Text.Json;
using MailMcp.Accounts;
using MailMcp.Cli;
using MailMcp.Tools;

namespace MailMcp.Tests;

/// <summary>Flags, moves, Trash and new folders, through a real MCP client and the fake mail server.</summary>
public sealed class OrganizeTests : IAsyncDisposable
{
    private const Capability All = Capability.Read | Capability.Draft | Capability.Organize | Capability.Trash;

    private readonly FakeImapServer _mail = new();
    private readonly string _root = Directory.CreateTempSubdirectory("mailmcp-test-").FullName;

    public OrganizeTests()
    {
        _mail.Folders["Drafts"] = new FakeFolder("\\Drafts");
        _mail.Folders["Sent"] = new FakeFolder("\\Sent");
        _mail.Folders["Spam"] = new FakeFolder("\\Junk");
        _mail.Folders["Trash"] = new FakeFolder("\\Trash");
        _mail.Folders["Trash/Old"] = new FakeFolder();
        _mail.Folders["Archive"] = new FakeFolder("\\Archive");
        _mail.Folders["Press"] = new FakeFolder();
        for (var uid = 1u; uid <= 4; uid++)
        {
            Add("INBOX", uid);
        }
    }

    public async ValueTask DisposeAsync()
    {
        GuardedTool.Limit = GuardedTool.DefaultLimit;
        await _mail.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private FakeMessage Add(string folder, uint uid, params string[] flags)
    {
        var message = new FakeMessage { Uid = uid, Raw = $"From: a@example.com\r\nSubject: {folder} {uid}\r\n\r\ntext\r\n", Flags = [.. flags] };
        _mail.Folders[folder].Messages.Add(message);
        return message;
    }

    private Account Account(Capability capabilities = All) => Session.AccountFor(_mail) with { Capabilities = capabilities, DraftsFolder = "Drafts", TrashFolder = "Trash" };

    private Task<Session> StartAsync(Account? account = null) => Session.StartAsync([account ?? Account()], journalFolder: Path.Combine(_root, "journal"));

    private static string Ref(Session session, uint uid, string folder = "INBOX") => $"work.{session.Vault.Accounts[0].Tag}:{folder}:1000:{uid}";

    private static object Move(Session session, string to, params uint[] uids) => new { refs = uids.Select(u => Ref(session, u)).ToArray(), to };

    private static object Refs(Session session, params uint[] uids) => new { refs = uids.Select(u => Ref(session, u)).ToArray() };

    private uint[] Uids(string folder) => [.. _mail.Folders[folder].Messages.Select(m => m.Uid)];

    private static string?[] Outcomes(JsonElement answer) => [.. answer.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("outcome").GetString())];

    private static string? NewRef(JsonElement answer, int index = 0) =>
        answer.GetProperty("items")[index].TryGetProperty("newRef", out var value) ? value.GetString() : null;

    // Flags

    [Fact]
    public async Task Flags_are_changed_and_the_earlier_state_is_reported()
    {
        _mail.Folders["INBOX"].Messages[1].Flags.UnionWith(["\\Seen", "\\Answered"]);
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_set_flags", new { refs = new[] { Ref(session, 1), Ref(session, 2) }, read = true, flagged = true });

        Assert.Equal([false, true], answer.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("previous").GetProperty("read").GetBoolean()));
        Assert.True(_mail.Folders["INBOX"].Messages[0].Flags.SetEquals(["\\Seen", "\\Flagged"]));
        Assert.True(_mail.Folders["INBOX"].Messages[1].Flags.SetEquals(["\\Seen", "\\Answered", "\\Flagged"]));
        Assert.Empty(_mail.Folders["INBOX"].Messages[2].Flags);

        await session.CallAsync("mail_set_flags", new { refs = new[] { Ref(session, 2) }, flagged = false });
        Assert.True(_mail.Folders["INBOX"].Messages[1].Flags.SetEquals(["\\Seen", "\\Answered"]));
    }

    [Fact]
    public async Task Lost_connection_does_not_change_the_reported_earlier_state()
    {
        await using var session = await StartAsync();
        await session.CallAsync("mail_search");
        _mail.LoseAnswerOn = "UID STORE";

        var answer = await session.CallAsync("mail_set_flags", new { refs = new[] { Ref(session, 1) }, read = true });

        Assert.False(answer.GetProperty("items")[0].GetProperty("previous").GetProperty("read").GetBoolean());
        Assert.Contains("\\Seen", _mail.Folders["INBOX"].Messages[0].Flags);
    }

    [Fact]
    public async Task Folder_is_left_read_only_after_every_change()
    {
        await using var session = await StartAsync();
        await session.CallAsync("mail_set_flags", new { refs = new[] { Ref(session, 1) }, read = true });
        Assert.StartsWith("EXAMINE INBOX", _mail.Commands.Last());
        await session.ErrorAsync("mail_trash", new { refs = new[] { Ref(session, 1).Replace(":1000:", ":999:") } });
        Assert.StartsWith("EXAMINE INBOX", _mail.Commands.Last());
    }

    // Moving

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Emails_are_moved_and_can_be_moved_back(bool serverCanMove)
    {
        _mail.Move = serverCanMove;
        Add("Press", 7);
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_move", Move(session, "Press", 1, 3));

        Assert.Equal(["done", "done"], Outcomes(answer));
        Assert.Equal([2u, 4u], Uids("INBOX"));
        Assert.Equal([7u, 8u, 9u], Uids("Press"));
        Assert.Equal(Ref(session, 9, "Press"), NewRef(answer, 1));
        Assert.DoesNotContain("\\Deleted", _mail.Folders["Press"].Messages.SelectMany(m => m.Flags));

        await session.CallAsync("mail_move", new { refs = new[] { NewRef(answer, 1) }, to = "inbox" });
        Assert.Equal("INBOX 3", _mail.Folders["INBOX"].Messages[^1].Mime().Subject);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Emails_others_marked_as_deleted_are_never_removed(bool serverCanMove)
    {
        _mail.Move = serverCanMove;
        _mail.Folders["INBOX"].Messages[3].Flags.Add("\\Deleted");
        await using var session = await StartAsync();

        await session.CallAsync("mail_move", Move(session, "archive", 1));
        await session.CallAsync("mail_set_flags", new { refs = new[] { Ref(session, 2) }, read = true });
        Assert.Equal("stale_reference", await session.ErrorAsync("mail_trash", Refs(session, 4)));
        await session.CallAsync("mail_search", new { folders = new[] { "INBOX", "Press" } });
        await session.CallAsync("mail_trash", Refs(session, 2));

        Assert.Equal([3u, 4u], Uids("INBOX"));
        Assert.Empty(_mail.ClearedOut);
        Assert.DoesNotContain(_mail.Commands, c => c is "EXPUNGE" or "CLOSE");
    }

    [Fact]
    public async Task Server_without_safe_removal_is_refused()
    {
        _mail.UidPlus = false;
        foreach (var move in new[] { false, true })
        {
            _mail.Move = move;
            await using var session = await StartAsync();
            Assert.Equal("unsupported_by_server", await session.ErrorAsync("mail_move", Move(session, "Press", 1)));
        }

        Assert.Equal(4, Uids("INBOX").Length);
        Assert.DoesNotContain(_mail.Commands, c => c.StartsWith("UID COPY") || c.StartsWith("UID MOVE") || c.StartsWith("UID STORE"));
    }

    /// <summary>The connection is lost before or after the server has carried out each command.</summary>
    [Theory]
    [InlineData(true, "UID MOVE", false, "failed", 4, 0)]
    [InlineData(true, "UID MOVE", true, "unknown", 3, 1)]
    [InlineData(false, "UID COPY", false, "unknown", 4, 0)]
    [InlineData(false, "UID COPY", true, "unknown", 4, 1)]
    [InlineData(false, "UID STORE", false, "copied_not_removed", 4, 1)]
    [InlineData(false, "UID STORE", true, "copied_not_removed", 4, 1)]
    [InlineData(false, "UID EXPUNGE", false, "copied_not_removed", 4, 1)]
    [InlineData(false, "UID EXPUNGE", true, "done", 3, 1)]
    public async Task Lost_connection_never_loses_or_doubles_an_email(bool serverCanMove, string verb, bool carriedOut, string outcome, int inInbox, int inPress)
    {
        foreach (var reused in new[] { false, true })
        {
            _mail.Move = serverCanMove;
            await using var session = await StartAsync();
            if (reused)
            {
                await session.CallAsync("mail_search");
            }

            (_mail.LoseAnswerOn, _mail.DropOnceOn) = carriedOut ? (verb, null) : ((string?)null, verb);
            var raw = await session.RawAsync("mail_move", Move(session, "Press", 1));
            var text = ((ModelContextProtocol.Protocol.TextContentBlock)raw.Content[0]).Text;

            Assert.Equal(outcome == "failed", raw.IsError == true);
            Assert.True(outcome == "failed" || Outcomes(JsonDocument.Parse(text).RootElement)[0] == outcome, text);
            Assert.Equal((inInbox, inPress), (Uids("INBOX").Length, Uids("Press").Length));

            // Start again from the beginning.
            _mail.Folders["INBOX"].Messages.Clear();
            _mail.Folders["Press"].Messages.Clear();
            for (var uid = 1u; uid <= 4; uid++)
            {
                Add("INBOX", uid);
            }
        }
    }

    [Theory]
    [InlineData(true, "UID MOVE", "failed", 0)]
    [InlineData(false, "UID COPY", "failed", 0)]
    [InlineData(false, "UID STORE", "copied_not_removed", 1)]
    [InlineData(false, "UID EXPUNGE", "copied_not_removed", 1)]
    public async Task Refusal_by_the_server_is_reported_as_it_is(bool serverCanMove, string verb, string outcome, int inPress)
    {
        _mail.Move = serverCanMove;
        _mail.RefuseOn = verb;
        await using var session = await StartAsync();

        var raw = await session.RawAsync("mail_move", Move(session, "Press", 1));

        var text = ((ModelContextProtocol.Protocol.TextContentBlock)raw.Content[0]).Text;
        Assert.Contains(outcome == "failed" ? "server_refused" : outcome, text);
        Assert.DoesNotContain("marker", text);
        Assert.Equal((4, inPress), (Uids("INBOX").Length, Uids("Press").Length));
    }

    [Fact]
    public async Task Server_that_does_not_name_the_copy_keeps_the_original()
    {
        _mail.ReportCopiedUids = false;
        await using var session = await StartAsync();
        Assert.Equal(["copied_not_removed"], Outcomes(await session.CallAsync("mail_move", Move(session, "Press", 1))));
        Assert.Contains(1u, Uids("INBOX"));

        // With the safe command there is only no new reference.
        _mail.Move = true;
        await using var second = await StartAsync();
        var answer = await second.CallAsync("mail_move", Move(second, "Press", 2));
        Assert.Equal(["done"], Outcomes(answer));
        Assert.Null(NewRef(answer));
    }

    [Fact]
    public async Task Time_running_out_during_a_move_is_reported_as_unknown()
    {
        _mail.Move = true;
        _mail.HangOn = "UID MOVE";
        GuardedTool.Limit = TimeSpan.FromSeconds(2);
        await using var session = await StartAsync();

        Assert.Equal(["unknown"], Outcomes(await session.CallAsync("mail_move", Move(session, "Press", 1))));
    }

    [Fact]
    public async Task Each_email_gets_its_own_result()
    {
        _mail.Move = true;
        Add("Press", 1);
        Add("Archive", 5);
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_move", new
        {
            refs = new[] { Ref(session, 1), Ref(session, 99), Ref(session, 1, "Press"), Ref(session, 5, "Archive"), Ref(session, 1, "Gone"), Ref(session, 1) },
            to = "Press",
        });

        Assert.Equal(["done", "failed", "failed", "done", "failed"], Outcomes(answer));
        Assert.Equal((2, 3), (answer.GetProperty("done").GetInt32(), answer.GetProperty("notDone").GetInt32()));
        Assert.True(answer.GetProperty("explanations").TryGetProperty("stale_reference", out _));
        Assert.Equal(3, Uids("Press").Length);
    }

    [Theory]
    [InlineData("Trash")]
    [InlineData("trash/old")]
    [InlineData("Trash/Old")]
    [InlineData("Spam")]
    [InlineData("Drafts")]
    [InlineData("Sent")]
    [InlineData("Nowhere")]
    public async Task Protected_and_missing_folders_are_refused_as_targets(string to)
    {
        await using var session = await StartAsync();
        Assert.Contains(await session.ErrorAsync("mail_move", Move(session, to, 1)), new[] { "invalid_argument", "folder_not_found" });
        Assert.Equal(4, Uids("INBOX").Length);
    }

    [Fact]
    public async Task Folders_the_user_confirmed_are_protected_whatever_they_are_called()
    {
        _mail.Folders["Utgått"] = new FakeFolder();
        _mail.Folders["Gesendet"] = new FakeFolder();
        Add("Gesendet", 1);
        await using var session = await StartAsync(Account() with { SentFolder = "Gesendet", JunkFolder = "Press" });

        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_move", Move(session, "Press", 1)));
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_move", new { refs = new[] { Ref(session, 1, "Gesendet") }, to = "inbox" }));
    }

    [Fact]
    public async Task Emails_can_be_rescued_from_junk_and_Trash()
    {
        Add("Spam", 1);
        Add("Trash", 1);
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_move", new { refs = new[] { Ref(session, 1, "Spam"), Ref(session, 1, "Trash") }, to = "inbox" });

        Assert.Equal(["done", "done"], Outcomes(answer));
        Assert.Equal(6, Uids("INBOX").Length);
    }

    // Trash

    [Fact]
    public async Task Trash_moves_and_removes_nothing_for_good()
    {
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_trash", Refs(session, 1, 2));

        Assert.Equal("Trash", answer.GetProperty("movedTo").GetString());
        Assert.Equal((2, 2), (Uids("INBOX").Length, Uids("Trash").Length));
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_trash", new { refs = new[] { NewRef(answer) } }));
        Assert.Equal(2, Uids("Trash").Length);
    }

    [Fact]
    public async Task Missing_Trash_folder_is_explained()
    {
        await using var session = await StartAsync(Account() with { TrashFolder = "Gone" });
        Assert.Equal("no_trash_folder", await session.ErrorAsync("mail_trash", Refs(session, 1)));
        Assert.Equal(4, Uids("INBOX").Length);
    }

    [Fact]
    public async Task Only_its_own_unchanged_drafts_can_be_removed()
    {
        await using var session = await StartAsync();
        var mine = await session.CallAsync("mail_create_draft",
            new { requestId = "request-1", kind = "new", account = "work", to = new[] { "kari@example.com" }, subject = "s", body = "x" });
        var reference = mine.GetProperty("ref").GetString();

        // Saved again by the user's mail program: same content, new number.
        _mail.Folders["Drafts"].Messages.Add(new FakeMessage { Uid = 9, Raw = _mail.Folders["Drafts"].Messages[0].Raw });

        Assert.Equal("draft_not_ours", await session.ErrorAsync("mail_trash", new { refs = new[] { reference, Ref(session, 9, "Drafts") } }));
        Assert.Equal(2, Uids("Drafts").Length);
        await session.CallAsync("mail_trash", new { refs = new[] { reference } });
        Assert.Equal([9u], Uids("Drafts"));
    }

    // Folders

    [Fact]
    public async Task Folder_is_created_once()
    {
        await using var session = await StartAsync();

        var first = await session.CallAsync("mail_create_folder", new { account = "work", name = "Biler 2026", parent = "Press" });
        var second = await session.CallAsync("mail_create_folder", new { account = "work", name = "biler 2026", parent = "Press" });

        Assert.Equal("Press/Biler 2026", first.GetProperty("folder").GetString());
        Assert.Equal((true, false), (first.GetProperty("created").GetBoolean(), second.GetProperty("created").GetBoolean()));
        Assert.Contains("Press/Biler 2026", _mail.Folders.Keys);
        Assert.Contains(_mail.Commands, c => c.StartsWith("SUBSCRIBE"));
    }

    [Theory]
    [InlineData("a/b", null)]
    [InlineData("", null)]
    [InlineData(" a", null)]
    [InlineData("a\r\nb", null)]
    [InlineData("a‮b", null)]
    [InlineData("*", null)]
    [InlineData("Papirkurv", null)]
    [InlineData("inbox", null)]
    [InlineData("a", "Trash")]
    [InlineData("a", "Sent")]
    [InlineData("a", "Nowhere")]
    public async Task Unsuitable_folders_are_not_created(string name, string? parent)
    {
        var before = _mail.Folders.Count;
        await using var session = await StartAsync();
        await session.ErrorAsync("mail_create_folder", new { account = "work", name, parent });
        Assert.Equal(before, _mail.Folders.Count);
    }

    // Permissions and limits

    [Theory]
    [InlineData(Capability.Organize, "mail_set_flags mail_move mail_create_folder")]
    [InlineData(Capability.Trash, "mail_trash")]
    [InlineData(Capability.Read, "")]
    public async Task Each_permission_gives_its_own_tools(Capability capability, string tools)
    {
        await using var session = await StartAsync(Account(Capability.Read | capability));
        var names = (await session.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken)).Select(t => t.Name).ToHashSet();
        string[] all = ["mail_set_flags", "mail_move", "mail_create_folder", "mail_trash"];
        Assert.Equal(tools.Split(' ', StringSplitOptions.RemoveEmptyEntries), all.Where(names.Contains));
        Assert.Contains(capability == Capability.Read ? "cannot change, delete or send" : "cannot send email or delete it for good", session.Client.ServerInstructions);
    }

    [Theory]
    [InlineData("SELECT")]
    [InlineData("AUTHENTICATE")]
    public async Task Permission_withdrawn_during_the_call_stops_the_change(string when)
    {
        await using var session = await StartAsync();
        _mail.OnCommand = verb =>
        {
            if (verb == when)
            {
                session.Vault.Accounts[0] = session.Vault.Accounts[0] with { Capabilities = Capability.Read };
            }
        };

        Assert.Equal("not_permitted", await session.ErrorAsync("mail_trash", Refs(session, 1)));
        Assert.Equal(4, Uids("INBOX").Length);
        Assert.Empty(Uids("Trash"));
    }

    [Fact]
    public async Task Limits_and_unclear_arguments_are_refused()
    {
        await using var session = await StartAsync();
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_trash", Refs(session, [.. Enumerable.Range(1, 51).Select(i => (uint)i)])));
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_trash", Refs(session)));
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_set_flags", Refs(session, 1)));
        Assert.Equal("stale_reference", await session.ErrorAsync("mail_trash", new { refs = new[] { "work.zzzzzz:INBOX:1000:1" } }));
        Assert.Equal("stale_reference", await session.ErrorAsync("mail_trash", new { refs = new[] { Ref(session, 1).Replace(":1000:", ":999:") } }));
        Assert.Equal(4, Uids("INBOX").Length);
    }

    [Fact]
    public async Task Fifty_emails_fit_in_one_answer()
    {
        _mail.Move = true;
        for (var uid = 5u; uid <= 50; uid++)
        {
            Add("INBOX", uid);
        }

        await using var session = await StartAsync();
        var answer = await session.CallAsync("mail_move", Move(session, "Press", [.. Enumerable.Range(1, 50).Select(i => (uint)i)]));

        Assert.Equal(50, answer.GetProperty("done").GetInt32());
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(answer.GetRawText()) <= Answer.MaxBytes);
    }

    [Fact]
    public async Task Folder_the_server_opens_read_only_is_explained()
    {
        _mail.SelectIsReadOnly = true;
        await using var session = await StartAsync();
        Assert.Equal("read_only_folder", await session.ErrorAsync("mail_set_flags", new { refs = new[] { Ref(session, 1) }, read = true }));
    }

    [Fact]
    public void Allowing_one_thing_keeps_folders_set_for_another()
    {
        var saved = Account() with { SentFolder = "Sent" };

        var trash = AccountCommands.Merge(saved, saved with { TrashFolder = "Bin", DraftsFolder = null }, Capability.Trash);
        var organize = AccountCommands.Merge(saved, saved with { TrashFolder = null, DraftsFolder = null, SentFolder = "S" }, Capability.Organize);

        Assert.Equal(("Bin", "Drafts", "Sent"), (trash.TrashFolder, trash.DraftsFolder, trash.SentFolder));
        Assert.Equal(("Trash", "Drafts", "S"), (organize.TrashFolder, organize.DraftsFolder, organize.SentFolder));
    }
}
