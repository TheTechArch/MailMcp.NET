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

        // Each folder its own, so that a reference to the wrong folder cannot happen to fit.
        var validity = 1000u;
        foreach (var folder in _mail.Folders.Values)
        {
            folder.UidValidity = validity++;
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

    /// <summary>As after the user confirmed the folders in a terminal, unless the account says otherwise.</summary>
    private Task<Session> StartAsync(Account? account = null)
    {
        account ??= Account();
        account = account.FolderValidity is not null ? account : account with
        {
            FolderValidity = new FolderMarks(account.ConfirmedFolders().Where(_mail.Folders.ContainsKey).ToDictionary(p => p, p => _mail.Folders[p].UidValidity)),
        };
        return Session.StartAsync([account], journalFolder: Path.Combine(_root, "journal"));
    }

    private string Ref(Session session, uint uid, string folder = "INBOX") =>
        $"work.{session.Vault.Accounts[0].Tag}:{folder}:{(_mail.Folders.TryGetValue(folder, out var known) ? known.UidValidity : 1000)}:{uid}";

    private object Move(Session session, string to, params uint[] uids) => new { refs = uids.Select(u => Ref(session, u)).ToArray(), to };

    private object Refs(Session session, params uint[] uids) => new { refs = uids.Select(u => Ref(session, u)).ToArray() };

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
        AssertLeft();
        await session.ErrorAsync("mail_trash", new { refs = new[] { Ref(session, 1).Replace(":1000:", ":999:") } });
        AssertLeft();

        // Also when the first look at the emails is refused.
        _mail.RefuseOn = "UID FETCH";
        await session.ErrorAsync("mail_trash", Refs(session, 1));
        AssertLeft();

        void AssertLeft() => Assert.StartsWith("EXAMINE", _mail.Commands.Last(c => c.StartsWith("SELECT") || c.StartsWith("EXAMINE")));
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
    [InlineData(true, "UID MOVE", false, "unknown", 4, 0)]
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

            else
            {
                // The folders are listed first, so the connection must be replaced after that to be a new one here.
                var replaced = false;
                _mail.OnCommand = v =>
                {
                    if (v == "SELECT" && !replaced)
                    {
                        replaced = true;
                        _mail.DropConnections();
                    }
                };
            }

            (_mail.LoseAnswerOn, _mail.DropOnceOn) = carriedOut ? (verb, null) : ((string?)null, verb);
            var raw = await session.RawAsync("mail_move", Move(session, "Press", 1));
            var text = ((ModelContextProtocol.Protocol.TextContentBlock)raw.Content[0]).Text;

            Assert.True(raw.IsError != true && Outcomes(JsonDocument.Parse(text).RootElement)[0] == outcome, text);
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
    [InlineData(true, "UID MOVE", "unknown_outcome", 0)]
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

        // With the safe command it is not known where the email went: it may also have been removed by someone else.
        _mail.Move = true;
        await using var second = await StartAsync();
        var answer = await second.CallAsync("mail_move", Move(second, "Press", 2));
        Assert.Equal(["unknown"], Outcomes(answer));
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
        Assert.Equal((2, 3, 0), (answer.GetProperty("done").GetInt32(), answer.GetProperty("failed").GetInt32(), answer.GetProperty("uncertain").GetInt32()));
        Assert.True(answer.GetProperty("explanations").TryGetProperty("stale_reference", out _));
        Assert.Equal(3, Uids("Press").Length);
    }

    [Theory]
    [InlineData("Trash")]
    [InlineData("Trash/Old")]
    [InlineData("Spam")]
    [InlineData("Drafts")]
    [InlineData("Sent")]
    [InlineData("[Mail]/All Mail")]
    [InlineData("Old mail/Papirkurv")]
    [InlineData("Outbox")]
    [InlineData("Nowhere", "folder_not_found")]
    public async Task Protected_and_missing_folders_are_refused_as_targets(string to, string code = "invalid_argument")
    {
        _mail.Folders["[Mail]/All Mail"] = new FakeFolder();
        _mail.Folders["Old mail/Papirkurv"] = new FakeFolder();
        _mail.Folders["Outbox"] = new FakeFolder();
        await using var session = await StartAsync();
        Assert.Equal(code, await session.ErrorAsync("mail_move", Move(session, to, 1)));
        Assert.Equal(4, Uids("INBOX").Length);
    }

    [Fact]
    public async Task Folders_the_user_confirmed_are_protected_whatever_they_are_called()
    {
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
        Assert.Contains(capability == Capability.Read ? "cannot change or delete existing email" : "cannot delete email for good", session.Client.ServerInstructions);
        Assert.Contains("cannot send email", session.Client.ServerInstructions);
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

        var trash = AccountCommands.Merge(saved, saved with { TrashFolder = "Bin", SentFolder = "S" }, Capability.Trash);
        var organize = AccountCommands.Merge(saved, saved with { TrashFolder = null, SentFolder = "S", OutboxFolder = "X" }, Capability.Organize);

        Assert.Equal(("Bin", "Drafts", "Sent"), (trash.TrashFolder, trash.DraftsFolder, trash.SentFolder));
        Assert.Equal((null, "Drafts", "S", null), (organize.TrashFolder, organize.DraftsFolder, organize.SentFolder, organize.OutboxFolder));
    }

    // Found in review

    [Fact]
    public async Task Draft_found_again_after_a_lost_answer_is_not_taken_for_unchanged()
    {
        await using var session = await StartAsync();
        var request = new { requestId = "request-1", kind = "new", account = "work", to = new[] { "kari@example.com" }, subject = "s", body = "x" };
        _mail.LoseAppendAnswer = true;
        await session.RawAsync("mail_create_draft", request);

        // The user's mail program saves the edited draft with the same Message-ID.
        var drafts = _mail.Folders["Drafts"];
        var first = Assert.Single(drafts.Messages);
        drafts.Remove(first);
        drafts.Messages.Add(new FakeMessage { Uid = 9, Raw = first.Raw + "edited", Flags = [.. first.Flags] });

        var found = await session.CallAsync("mail_create_draft", request);
        Assert.Equal(Ref(session, 9, "Drafts"), found.GetProperty("ref").GetString());
        Assert.Equal("draft_not_ours", await session.ErrorAsync("mail_trash", Refs("Drafts", session, 9)));
        Assert.Single(drafts.Messages);
    }

    private object Refs(string folder, Session session, params uint[] uids) => new { refs = uids.Select(u => Ref(session, u, folder)).ToArray() };

    [Fact]
    public async Task Drafts_are_protected_in_every_folder()
    {
        Add("Press", 1, "\\Draft");
        Add("Press", 2);
        await using var session = await StartAsync();

        Assert.Equal("draft_not_ours", await session.ErrorAsync("mail_trash", Refs("Press", session, 1)));
        Assert.Equal(["failed", "done"], Outcomes(await session.CallAsync("mail_trash", Refs("Press", session, 1, 2))));
        Assert.Equal([1u], Uids("Press"));
    }

    [Theory]
    [InlineData("Trash")]
    [InlineData("Sent")]
    [InlineData("Drafts")]
    [InlineData("Spam")]
    public async Task Renamed_special_folder_stops_all_moves(string renamed)
    {
        _mail.Folders["Something"] = new FakeFolder();
        _mail.Folders.Remove(renamed);
        _mail.Folders.Remove("Trash/Old");
        await using var session = await StartAsync(Account() with { SentFolder = "Sent", JunkFolder = "Spam" });

        Assert.Equal("folders_changed", await session.ErrorAsync("mail_move", Move(session, "Something", 1)));
        Assert.Equal(4, Uids("INBOX").Length);
    }

    [Fact]
    public async Task Trash_folder_replaced_by_the_mail_host_is_noticed()
    {
        _mail.Folders["Trash"] = new FakeFolder();
        _mail.Folders["Deleted"] = new FakeFolder("\\Trash");
        await using var session = await StartAsync();

        Assert.Equal("folders_changed", await session.ErrorAsync("mail_trash", Refs(session, 1)));
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_move", Move(session, "Deleted", 1)));
    }

    [Fact]
    public async Task Folder_that_is_not_listed_is_no_source()
    {
        // Can be opened, but is not among the user's own folders.
        _mail.Prefix = "INBOX/";
        _mail.Folders["INBOX/Trash"] = new FakeFolder("\\Trash");
        _mail.Folders["shared/Drafts"] = new FakeFolder();
        Add("shared/Drafts", 1);
        await using var session = await StartAsync(Account() with { TrashFolder = "INBOX/Trash", DraftsFolder = null });

        Assert.Equal("folder_not_found", await session.ErrorAsync("mail_trash", Refs("shared/Drafts", session, 1)));
        Assert.Single(_mail.Folders["shared/Drafts"].Messages);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Email_that_vanishes_during_the_move_is_not_reported_as_moved(bool serverCanMove)
    {
        _mail.Move = serverCanMove;
        await using var session = await StartAsync();
        _mail.OnCommand = v =>
        {
            if (v is "UID MOVE" or "UID COPY")
            {
                _mail.Folders["INBOX"].Messages.RemoveAll(m => m.Uid == 2);
            }
        };

        var outcomes = Outcomes(await session.CallAsync("mail_move", Move(session, "Press", 1, 2)));

        Assert.Equal("done", outcomes[0]);
        Assert.Contains(outcomes[1], new[] { "failed", "unknown" });
        Assert.Single(Uids("Press"));
    }

    [Fact]
    public async Task Copy_marked_as_deleted_at_the_last_moment_keeps_the_original()
    {
        await using var session = await StartAsync();
        _mail.OnCommand = v =>
        {
            if (v == "UID COPY")
            {
                _mail.Folders["INBOX"].Messages[0].Flags.Add("\\Deleted");
            }
        };

        // Its copy got the mark too, so it is not a copy to rely on.
        var answer = await session.CallAsync("mail_move", Move(session, "Press", 1, 2));
        Assert.Equal(["unknown", "done"], Outcomes(answer));
        Assert.Equal("copy_not_confirmed", answer.GetProperty("items")[0].GetProperty("code").GetString());
        Assert.Null(NewRef(answer));
        Assert.Equal([1u, 3u, 4u], Uids("INBOX"));
    }

    [Fact]
    public async Task Move_that_stops_halfway_is_not_reported_as_failed_for_all()
    {
        (_mail.Move, _mail.MoveStopsHalfway) = (true, true);
        await using var session = await StartAsync();

        // A refused move may leave a copy behind, so the one that stayed is not reported as plainly failed either.
        Assert.Equal(["unknown", "unknown"], Outcomes(await session.CallAsync("mail_move", Move(session, "Press", 1, 2))));
        Assert.Equal([2u, 3u, 4u], Uids("INBOX"));
        Assert.Single(Uids("Press"));
    }

    [Fact]
    public async Task Earlier_results_are_kept_when_the_target_disappears()
    {
        _mail.Move = true;
        Add("Archive", 5);
        await using var session = await StartAsync();
        var selects = 0;
        _mail.OnCommand = v =>
        {
            if (v == "SELECT" && ++selects == 2)
            {
                _mail.Folders.Remove("Press");
                _mail.DropConnections();
            }
        };

        var answer = await session.CallAsync("mail_move", new { refs = new[] { Ref(session, 1), Ref(session, 5, "Archive") }, to = "Press" });

        Assert.Equal(["done", "failed"], Outcomes(answer));
        Assert.NotNull(NewRef(answer));
        Assert.Single(Uids("Archive"));
    }

    [Fact]
    public async Task Withdrawn_permission_stops_before_the_next_mark()
    {
        await using var session = await StartAsync();
        _mail.Folders["INBOX"].Messages[0].Flags.Add("\\Flagged");
        _mail.OnCommand = v =>
        {
            if (v == "UID STORE")
            {
                session.Vault.Accounts[0] = session.Vault.Accounts[0] with { Capabilities = Capability.Read };
            }
        };

        var answer = await session.CallAsync("mail_set_flags", new { refs = new[] { Ref(session, 1) }, read = true, flagged = false });

        Assert.Equal(["unknown"], Outcomes(answer));
        Assert.Single(_mail.Commands, c => c.StartsWith("UID STORE"));
        Assert.True(answer.GetProperty("items")[0].GetProperty("previous").GetProperty("flagged").GetBoolean());
    }

    [Fact]
    public async Task Marks_changed_only_in_part_are_reported_with_the_earlier_state()
    {
        await using var session = await StartAsync();
        _mail.Folders["INBOX"].Messages[0].Flags.Add("\\Flagged");
        var stores = 0;
        _mail.OnCommand = v => _mail.RefuseOn = v == "UID STORE" && ++stores == 2 ? v : null;

        var answer = await session.CallAsync("mail_set_flags", new { refs = new[] { Ref(session, 1) }, read = true, flagged = false });

        Assert.Equal(["unknown"], Outcomes(answer));
        Assert.True(answer.GetProperty("items")[0].TryGetProperty("previous", out _));
    }

    [Fact]
    public async Task Marks_the_server_does_not_keep_are_refused()
    {
        _mail.Folders["INBOX"].PermanentFlags = "\\Seen";
        await using var session = await StartAsync();

        Assert.Equal("unsupported_by_server", await session.ErrorAsync("mail_set_flags", new { refs = new[] { Ref(session, 1) }, flagged = true }));
        Assert.Equal("unsupported_by_server", await session.ErrorAsync("mail_move", Move(session, "Press", 1)));
        Assert.Empty(Uids("Press"));

        _mail.Folders["INBOX"].PermanentFlags = null;
        await session.CallAsync("mail_set_flags", new { refs = new[] { Ref(session, 1) }, flagged = true });
        Assert.Contains("\\Flagged", _mail.Folders["INBOX"].Messages[0].Flags);
    }

    [Fact]
    public async Task Inbox_is_the_same_folder_however_it_is_written()
    {
        await using var session = await StartAsync();
        var reference = Ref(session, 1).Replace("INBOX", "inbox");
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_move", new { refs = new[] { reference }, to = "INBOX" }));
        Assert.Equal([1u, 2u, 3u, 4u], Uids("INBOX"));
        Assert.Equal(["done"], Outcomes(await session.CallAsync("mail_move", new { refs = new[] { reference }, to = "Press" })));
    }

    [Fact]
    public async Task Folder_made_before_a_lost_answer_counts_as_new()
    {
        await using var session = await StartAsync();
        await session.CallAsync("mail_search");
        _mail.LoseAnswerOn = "CREATE";

        var answer = await session.CallAsync("mail_create_folder", new { account = "work", name = "New" });

        Assert.True(answer.GetProperty("created").GetBoolean());
        Assert.Contains(_mail.Commands, c => c.StartsWith("SUBSCRIBE"));
    }

    [Fact]
    public async Task Other_separators_prefixes_and_letters_work()
    {
        (_mail.Separator, _mail.Prefix) = ('.', "INBOX.");
        foreach (var name in new[] { "Trash", "Trash/Old", "Drafts", "Sent", "Spam", "Archive", "Press" })
        {
            _mail.Folders.Remove(name);
        }

        _mail.Folders["INBOX.Søppel & rot"] = new FakeFolder("\\Trash");
        _mail.Folders["INBOX.Søppel & rot.Eldre"] = new FakeFolder();
        await using var session = await StartAsync(Account() with { DraftsFolder = null, TrashFolder = "INBOX.Søppel & rot" });

        var folder = await session.CallAsync("mail_create_folder", new { account = "work", name = "Blå & grønn" });
        Assert.Equal("INBOX.Blå & grønn", folder.GetProperty("folder").GetString());
        Assert.Equal("invalid_name", await session.ErrorAsync("mail_create_folder", new { account = "work", name = "a.b" }));
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_move", Move(session, "INBOX.Søppel & rot.Eldre", 1)));

        Assert.Equal(["done"], Outcomes(await session.CallAsync("mail_move", Move(session, "INBOX.Blå & grønn", 1))));
        Assert.Equal(["done"], Outcomes(await session.CallAsync("mail_trash", Refs("INBOX.Blå & grønn", session, 1))));
        Assert.Single(_mail.Folders["INBOX.Søppel & rot"].Messages);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Too_long_an_answer_is_refused_before_anything_is_moved(bool serverCanMove)
    {
        // Without the safe command every email is copied but not removed: the longest answer there is.
        (_mail.Move, _mail.ForgetUidPlusOnCopy) = (serverCanMove, !serverCanMove);
        var name = new string('\u4e00', 90);
        _mail.Folders[name] = new FakeFolder();
        for (var uid = 5u; uid <= 50; uid++)
        {
            Add("INBOX", uid);
        }

        await using var session = await StartAsync();
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_move", Move(session, name, [.. Enumerable.Range(1, 50).Select(i => (uint)i)])));
        Assert.Equal(50, Uids("INBOX").Length);

        // The largest number that is accepted must also fit.
        var most = 49;
        ModelContextProtocol.Protocol.CallToolResult last;
        while ((last = await session.RawAsync("mail_move", Move(session, name, [.. Enumerable.Range(1, most).Select(i => (uint)i)]))) is { IsError: true })
        {
            most--;
        }

        var text = ((ModelContextProtocol.Protocol.TextContentBlock)last.Content[0]).Text;
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(text) <= Answer.MaxBytes);
        Assert.Contains(serverCanMove ? "\"done\"" : "copied_not_removed", text);
        Assert.InRange(most, 20, 49);
    }

    [Theory]
    [InlineData("INBOX", "inbox", false, true)]
    [InlineData("Sent", "sent", false, true)]
    [InlineData("Sent", "sent", true, true)]
    [InlineData("Taken", null, false, true)]
    [InlineData("Free", null, false, false)]
    public void Trash_cannot_be_a_folder_with_another_purpose(string path, string? role, bool guessed, bool unsuitable) =>
        Assert.Equal(unsuitable, MailMcp.Mail.Folders.UnsuitableFor("trash", new MailMcp.Mail.FolderInfo(path, role, guessed, true, '/', role is null ? [] : [role]), ["Taken"], []));

    [Fact]
    public void Trash_cannot_be_inside_a_special_folder_but_may_be_inside_the_inbox()
    {
        List<MailMcp.Mail.FolderInfo> all =
        [
            new("INBOX", "inbox", false, true, '.', ["inbox"]), new("INBOX.Bin", null, false, true, '.', []),
            new("Sent", "sent", false, true, '.', ["sent"]), new("Sent.Bin", null, false, true, '.', []),
            new("Mine", null, false, true, '.', []), new("Mine.Bin", null, false, true, '.', []),
        ];
        Assert.Equal([false, true, false, false], new[] { "INBOX.Bin", "Sent.Bin", "Mine", "Mine.Bin" }
            .Select(p => MailMcp.Mail.Folders.UnsuitableFor("trash", all.First(f => f.Path == p), ["Mine.Other"], all)));
        Assert.True(MailMcp.Mail.Folders.UnsuitableFor("trash", all.First(f => f.Path == "Mine.Bin"), ["Mine"], all));
    }

    [Fact]
    public void Confirming_some_folders_keeps_what_is_known_of_the_others()
    {
        var saved = Account() with { FolderValidity = new FolderMarks { ["Drafts"] = 1, ["Trash"] = 2 } };
        var merged = AccountCommands.Merge(saved, saved with { FolderValidity = new FolderMarks { ["Trash"] = 3 } }, Capability.Trash);
        Assert.Equal([("Drafts", 1u), ("Trash", 3u)], merged.FolderValidity!.OrderBy(p => p.Key).Select(p => (p.Key, p.Value)));
    }

    [Fact]
    public async Task Special_folder_renamed_and_made_again_under_its_old_name_stops_moves()
    {
        // A host without special folder marks. The user's Trash is renamed, and a new folder takes the old name.
        _mail.Folders["Trash"] = new FakeFolder { UidValidity = 7000 };
        _mail.Folders["Bin"] = new FakeFolder();
        await using var session = await StartAsync(Account() with { FolderValidity = new FolderMarks { ["Drafts"] = _mail.Folders["Drafts"].UidValidity, ["Trash"] = 1 } });

        Assert.Equal("folders_changed", await session.ErrorAsync("mail_move", Move(session, "Bin", 1)));
        Assert.Equal("folders_changed", await session.ErrorAsync("mail_trash", Refs(session, 1)));
        Assert.Equal(4, Uids("INBOX").Length);
    }

    [Fact]
    public async Task Folders_confirmed_by_an_earlier_version_must_be_confirmed_again()
    {
        await using var session = await StartAsync(Account() with { FolderValidity = new FolderMarks() });
        Assert.Equal("folders_changed", await session.ErrorAsync("mail_move", Move(session, "Press", 1)));
        Assert.Equal(4, Uids("INBOX").Length);
    }

    [Fact]
    public async Task Missing_confirmed_folder_cannot_get_an_ordinary_successor()
    {
        await using var session = await StartAsync(Account() with { TrashFolder = "Bin" });
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_create_folder", new { account = "work", name = "bin" }));
        Assert.DoesNotContain("bin", _mail.Folders.Keys);
    }

    [Fact]
    public async Task Trash_that_lies_in_another_special_folder_is_not_used()
    {
        _mail.Folders["Trash"] = new FakeFolder();
        _mail.Folders["Sent/Old"] = new FakeFolder();
        await using var session = await StartAsync(Account() with { TrashFolder = "Sent/Old" });
        Assert.Equal("folders_changed", await session.ErrorAsync("mail_trash", Refs(session, 1)));
        Assert.Empty(Uids("Sent/Old"));
    }

    [Fact]
    public async Task Marks_that_cannot_be_checked_afterwards_are_not_reported_as_done()
    {
        await using var session = await StartAsync();
        _mail.OnCommand = v => _mail.RefuseOn = v == "UID STORE" ? "UID FETCH" : _mail.RefuseOn;

        var answer = await session.CallAsync("mail_set_flags", new { refs = new[] { Ref(session, 1) }, read = true });

        Assert.Equal(["unknown"], Outcomes(answer));
        Assert.False(answer.GetProperty("items")[0].GetProperty("previous").GetProperty("read").GetBoolean());
    }

    [Fact]
    public async Task Server_naming_a_message_that_was_not_asked_for_removes_nothing()
    {
        _mail.NameWrongSource = true;
        Add("INBOX", 101);
        await using var session = await StartAsync();

        var answer = await session.CallAsync("mail_move", Move(session, "Press", 1));

        // The copy was made, but the server's word on it is not used to remove anything.
        Assert.Equal(["copied_not_removed"], Outcomes(answer));
        Assert.Null(NewRef(answer));
        Assert.Equal(5, Uids("INBOX").Length);
        Assert.DoesNotContain(_mail.Commands, c => c.StartsWith("UID EXPUNGE") || c.StartsWith("UID STORE"));
    }

    [Fact]
    public async Task Server_that_stops_offering_UIDPLUS_during_a_move_gets_nothing_removed()
    {
        _mail.ForgetUidPlusOnCopy = true;
        await using var session = await StartAsync();

        Assert.Equal(["copied_not_removed"], Outcomes(await session.CallAsync("mail_move", Move(session, "Press", 1))));
        Assert.Equal((4, 1), (Uids("INBOX").Length, Uids("Press").Length));
        Assert.DoesNotContain(_mail.Commands, c => c.StartsWith("UID EXPUNGE") || c.StartsWith("EXPUNGE") || c.StartsWith("UID STORE"));
    }

    [Fact]
    public async Task One_email_written_as_INBOX_and_inbox_is_changed_once()
    {
        await using var session = await StartAsync();
        var answer = await session.CallAsync("mail_set_flags", new { refs = new[] { Ref(session, 1), Ref(session, 1).Replace(":INBOX:", ":inbox:") }, read = true });
        Assert.Equal(1, answer.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public void Trash_named_by_the_server_is_not_taken_when_it_is_also_something_else()
    {
        List<MailMcp.Mail.FolderInfo> all =
        [
            new("Drafts", "drafts", false, true, '/', ["drafts"]),
            new("Drafts/Bin", "trash", false, true, '/', ["trash"]),
            new("Both", "trash", false, true, '/', ["trash", "sent"]),
        ];
        Assert.Null(AccountCommands.NamedByServer(all, "trash", ["Drafts"]));
        Assert.Equal("Drafts", AccountCommands.NamedByServer(all, "drafts", [])?.Path);
    }

    [Fact]
    public async Task Longest_answer_fits_also_with_large_numbers()
    {
        // Large folder numbers and message numbers make the new references long.
        _mail.ForgetUidPlusOnCopy = true;
        var name = new string('\u4e00', 140);
        _mail.Folders[name] = new FakeFolder { UidValidity = 4_000_000_001 };
        _mail.Folders["INBOX"].UidValidity = 4_000_000_000;
        _mail.Folders["INBOX"].Messages.Clear();
        for (var uid = 4_000_000_000u; uid < 4_000_000_050; uid++)
        {
            Add("INBOX", uid);
        }

        await using var session = await StartAsync();
        var most = 50;
        ModelContextProtocol.Protocol.CallToolResult last;
        while ((last = await session.RawAsync("mail_move", Move(session, name, [.. Enumerable.Range(0, most).Select(i => 4_000_000_000u + (uint)i)]))) is { IsError: true })
        {
            most--;
        }

        var text = ((ModelContextProtocol.Protocol.TextContentBlock)last.Content[0]).Text;
        Assert.Contains("copied_not_removed", text);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(text) <= Answer.MaxBytes);
    }
}
