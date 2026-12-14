using System.Text;
using System.Text.Json;
using MailMcp.Accounts;
using MailMcp.Tools;

namespace MailMcp.Tests;

/// <summary>Everything through a real MCP client, our server, real TLS and a fake mail server.</summary>
public sealed class MailToolsTests : IAsyncDisposable
{
    private readonly FakeImapServer _mail = new();

    public async ValueTask DisposeAsync()
    {
        GuardedTool.Limit = GuardedTool.DefaultLimit;
        await _mail.DisposeAsync();
    }

    private static string Simple(string subject, string body = "Hello", string from = "Kari <kari@example.com>", string id = "a@example.com", string extra = "") =>
        $"From: {from}\r\nTo: me@example.com\r\nSubject: {subject}\r\nMessage-ID: <{id}>\r\n{extra}Content-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: 8bit\r\n\r\n{Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(body))}\r\n";

    private void Add(uint uid, string raw, string folder = "INBOX", DateTimeOffset? received = null, params string[] flags) =>
        _mail.Folders[folder].Messages.Add(new FakeMessage { Uid = uid, Raw = raw, Received = received ?? DateTimeOffset.Now.AddMinutes(uid - 10000.0), Flags = [.. flags] });

    private Task<Session> StartAsync() => Session.StartAsync([Session.AccountFor(_mail)]);

    private static List<string> Subjects(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("untrusted").GetProperty("subject").GetString()!)];

    private static string FirstRef(JsonElement page) => page.GetProperty("items")[0].GetProperty("ref").GetString()!;

    private static JsonElement Body(JsonElement answer) => answer.GetProperty("items")[0].GetProperty("untrusted").GetProperty("body");

    [Fact]
    public async Task Searches_and_reads_a_message()
    {
        Add(1, Simple("Pris på bil", "Hei! Rekkevidden er 520 km. Blåbærsyltetøy."));
        await using var session = await StartAsync();

        var page = await session.CallAsync("mail_search", new { text = "rekkevidden" });
        var message = await session.CallAsync("mail_read", new { refs = new[] { FirstRef(page) } });

        Assert.Equal(["Pris på bil"], Subjects(page));
        Assert.Equal("Hei! Rekkevidden er 520 km. Blåbærsyltetøy.", Body(message).GetString());
        Assert.True(page.TryGetProperty("searchedSince", out _));
    }

    [Fact]
    public async Task Only_reading_commands_reach_the_mail_server()
    {
        Add(1, Simple("One"));
        await using var session = await StartAsync();

        await session.CallAsync("mail_list_folders", new { account = "work" });
        var page = await session.CallAsync("mail_search", new { unread = true });
        await session.CallAsync("mail_read", new { refs = new[] { FirstRef(page) }, headers = true });

        string[] allowed = ["CAPABILITY", "AUTHENTICATE", "NAMESPACE", "LIST", "EXAMINE", "UID SEARCH", "UID FETCH", "UNSELECT", "CLOSE", "NOOP", "ID", "ENABLE"];
        Assert.All(_mail.Commands, c => Assert.Contains(allowed, a => c == a || c.StartsWith(a + " ")));
        Assert.DoesNotContain(_mail.Commands, c => c.Contains("BODY["));
    }

    [Fact]
    public async Task Pages_return_every_match_once_also_when_mail_arrives()
    {
        _mail.Folders["Sent"] = new FakeFolder("\\Sent");
        for (uint i = 1; i <= 70; i++)
        {
            Add(i, Simple($"in {i}", id: $"in{i}"));
            Add(i, Simple($"out {i}", id: $"out{i}"), "Sent");
        }

        await using var session = await StartAsync();
        var all = new List<string>();
        string? cursor = null;
        do
        {
            var page = await session.CallAsync("mail_search", new { folders = new[] { "inbox", "sent" }, limit = 30, cursor });
            all.AddRange(Subjects(page));
            cursor = page.TryGetProperty("nextCursor", out var next) ? next.GetString() : null;
            Add(1000 + (uint)all.Count, Simple("new"));
        }
        while (cursor is not null);

        Assert.Equal(140, all.Count);
        Assert.Equal(140, all.Distinct().Count());
        Assert.DoesNotContain("new", all);
    }

    [Fact]
    public async Task Later_pages_leave_out_new_mail_also_in_a_folder_that_gave_nothing_yet()
    {
        _mail.Folders["Old"] = new FakeFolder();
        for (uint i = 1; i <= 4; i++)
        {
            Add(i, Simple($"in {i}"));
            Add(i, Simple($"old {i}"), "Old", DateTimeOffset.Now.AddDays(-50));
        }

        await using var session = await StartAsync();
        var folders = new[] { "inbox", "Old" };
        var first = await session.CallAsync("mail_search", new { folders, limit = 2 });
        Add(50, Simple("NEW"), "Old");
        var second = await session.CallAsync("mail_search", new { folders, limit = 10, cursor = first.GetProperty("nextCursor").GetString() });

        Assert.Equal(["in 2", "in 1", "old 4", "old 3", "old 2", "old 1"], Subjects(second));
    }

    [Fact]
    public async Task Cursor_is_not_used_for_an_account_that_was_set_up_again()
    {
        Add(1, Simple("a"));
        Add(2, Simple("b"));
        await using var session = await StartAsync();
        var cursor = (await session.CallAsync("mail_search", new { subject = "", limit = 1 })).GetProperty("nextCursor").GetString();
        session.Vault.Accounts[0] = Session.AccountFor(_mail);
        var commands = _mail.Commands.Count;

        Assert.Equal("stale_reference", await session.ErrorAsync("mail_search", new { subject = "", limit = 1, cursor }));
        Assert.Equal(commands, _mail.Commands.Count);
    }

    [Fact]
    public async Task Update_about_another_message_is_not_a_result()
    {
        Add(1, Simple("wanted"));
        Add(2, Simple("other"));
        _mail.UnrelatedUpdate = "* 2 FETCH (UID 2 FLAGS (\\Seen))\r\n";
        await using var session = await StartAsync();

        Assert.Equal(["wanted"], Subjects(await session.CallAsync("mail_search", new { subject = "wanted" })));
    }

    [Fact]
    public async Task Billions_of_claimed_matches_are_refused_without_using_memory()
    {
        Add(1, Simple("a"));
        _mail.CompactSearchResult = "1:4294967294";
        await using var session = await StartAsync();
        var before = GC.GetTotalAllocatedBytes();

        var code = await session.ErrorAsync("mail_search", new { limit = 1 });
        Assert.True(code == "too_large", session.Log.ToString());
        Assert.True(GC.GetTotalAllocatedBytes() - before < 50_000_000);
    }

    [Fact]
    public async Task Search_leaves_out_deleted_mail_and_other_days()
    {
        var today = new DateTimeOffset(DateTime.Today);
        Add(1, Simple("yesterday"), received: today.AddMinutes(-1));
        Add(2, Simple("today"), received: today.AddMinutes(1));
        Add(3, Simple("deleted"), received: today.AddMinutes(1), flags: "\\Deleted");
        await using var session = await StartAsync();

        var page = await session.CallAsync("mail_search", new { since = DateTime.Today.ToString("yyyy-MM-dd") });

        Assert.Equal(["today"], Subjects(page));
    }

    [Fact]
    public async Task Finds_a_moved_message_by_exact_message_id()
    {
        _mail.Folders["Arkiv"] = new FakeFolder();
        Add(5, Simple("wanted", id: "abc@example.com"), "Arkiv");
        Add(6, Simple("longer id", id: "xabc@example.com"), "Arkiv");
        await using var session = await StartAsync();

        var page = await session.CallAsync("mail_search", new { messageId = "<abc@example.com>" });

        Assert.Equal(["wanted"], Subjects(page));
    }

    [Fact]
    public async Task Several_accounts_must_be_named_before_search_words_are_sent()
    {
        await using var other = new FakeImapServer();
        Add(1, Simple("confidential"));
        await using var session = await Session.StartAsync([Session.AccountFor(_mail), Session.AccountFor(other, "private")]);

        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_search", new { text = "confidential" }));
        await session.CallAsync("mail_search", new { accounts = new[] { "work" }, text = "confidential" });

        Assert.Equal(0, other.Connections);
        Assert.Equal(1, _mail.Connections);
    }

    [Fact]
    public async Task Removed_account_stops_working_without_restart()
    {
        Add(1, Simple("One"));
        await using var session = await StartAsync();
        var reference = FirstRef(await session.CallAsync("mail_search"));
        var commands = _mail.Commands.Count;

        session.Vault.Accounts.Clear();

        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_read", new { refs = new[] { reference } }));
        Assert.Equal(commands, _mail.Commands.Count);
    }

    [Fact]
    public async Task Reused_alias_does_not_open_another_persons_message()
    {
        Add(1, Simple("first mailbox"));
        await using var session = await StartAsync();
        var reference = FirstRef(await session.CallAsync("mail_search"));

        session.Vault.Accounts.Clear();
        session.Vault.Accounts.Add(Session.AccountFor(_mail));

        Assert.Equal("stale_reference", await session.ErrorAsync("mail_read", new { refs = new[] { reference } }));
    }

    [Fact]
    public async Task Rebuilt_folder_or_missing_message_is_stale()
    {
        Add(1, Simple("One"));
        await using var session = await StartAsync();
        var reference = FirstRef(await session.CallAsync("mail_search"));

        _mail.Folders["INBOX"].UidValidity = 2000;
        Assert.Equal("stale_reference", await session.ErrorAsync("mail_read", new { refs = new[] { reference } }));

        _mail.Folders["INBOX"].UidValidity = 1000;
        _mail.Folders["INBOX"].Messages.Clear();
        Assert.Equal("stale_reference", await session.ErrorAsync("mail_read", new { refs = new[] { reference } }));
    }

    [Fact]
    public async Task Account_without_permission_is_refused_before_any_connection()
    {
        var blocked = Session.AccountFor(_mail, "blocked") with { Capabilities = Capability.None };
        await using var open = new FakeImapServer();
        await using var session = await Session.StartAsync([blocked, Session.AccountFor(open)]);

        Assert.Equal("not_permitted", await session.ErrorAsync("mail_search", new { accounts = new[] { "blocked" } }));
        Assert.Equal("not_permitted", await session.ErrorAsync("mail_list_folders", new { account = "blocked" }));
        Assert.Equal("not_permitted", await session.ErrorAsync("mail_read", new { refs = new[] { $"blocked.{blocked.Tag}:INBOX:1:1" } }));
        Assert.Equal(0, _mail.Connections);
    }

    [Fact]
    public async Task Without_a_readable_account_only_the_account_list_is_offered()
    {
        await using var session = await Session.StartAsync([]);

        var tools = await session.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(["mail_list_accounts"], tools.Select(t => t.Name));
    }

    [Fact]
    public async Task Untrusted_certificate_and_plaintext_end_before_the_password_is_sent()
    {
        await using (var session = await Session.StartAsync([Session.AccountFor(_mail)], trustTestCertificate: false))
        {
            Assert.Equal("tls_failed", await session.ErrorAsync("mail_search"));
        }

        _mail.Plaintext = true;
        await using (var session = await StartAsync())
        {
            Assert.Equal("tls_failed", await session.ErrorAsync("mail_search"));
        }

        await using (var session = await Session.StartAsync([Session.AccountFor(_mail) with { Tls = TlsMode.StartTls }]))
        {
            Assert.Equal("tls_failed", await session.ErrorAsync("mail_search"));
        }

        Assert.DoesNotContain(_mail.Commands, c => c is "AUTHENTICATE" or "LOGIN");
    }

    [Fact]
    public async Task Wrong_password_is_tried_once_and_reveals_nothing()
    {
        await using var session = await Session.StartAsync([Session.AccountFor(_mail) with { Password = "wrong-marker" }]);

        var first = await session.RawAsync("mail_search");
        Assert.Equal("auth_required", await session.ErrorAsync("mail_search"));

        Assert.Single(_mail.Commands, "AUTHENTICATE");
        var seen = JsonSerializer.Serialize(first) + session.Log;
        Assert.Contains("auth_required", seen);
        Assert.DoesNotContain("marker", seen);
    }

    [Fact]
    public async Task Lost_connection_is_replaced()
    {
        Add(1, Simple("One"));
        await using var session = await StartAsync();
        await session.CallAsync("mail_search");

        _mail.DropConnections();
        Assert.Equal(["One"], Subjects(await session.CallAsync("mail_search")));

        _mail.DropOnceOn = "UID SEARCH";
        Assert.Equal(["One"], Subjects(await session.CallAsync("mail_search")));
    }

    [Fact]
    public async Task Silent_server_gives_timeout_and_the_next_call_works()
    {
        Add(1, Simple("One"));
        await using var session = await StartAsync();
        await session.CallAsync("mail_search");
        GuardedTool.Limit = TimeSpan.FromSeconds(1);
        _mail.HangOn = "UID SEARCH";

        Assert.Equal("timeout", await session.ErrorAsync("mail_search"));

        _mail.HangOn = null;
        GuardedTool.Limit = GuardedTool.DefaultLimit;
        Assert.Equal(["One"], Subjects(await session.CallAsync("mail_search")));
    }

    [Fact]
    public async Task Oversized_reply_ends_the_connection_instead_of_filling_memory()
    {
        Add(1, Simple("One"));
        await using var session = await StartAsync();
        _mail.FloodOn = "UID FETCH";

        Assert.Equal("too_large", await session.ErrorAsync("mail_search"));
    }

    [Fact]
    public async Task Text_from_senders_appears_only_under_untrusted()
    {
        const string marker = "zqmarkerqz";
        Add(1, $"From: {marker} <{marker}@example.com>\r\nReply-To: {marker}@evil.example\r\nTo: {marker}@example.com\r\nSubject: {marker}\r\nMessage-ID: <{marker}>\r\nReferences: <{marker}>\r\n"
            + $"Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Type: text/plain\r\n\r\n{marker}\r\n--b\r\nContent-Type: application/{marker}; name=\"{marker}.pdf\"\r\nContent-Disposition: attachment; filename=\"{marker}.pdf\"\r\nContent-Transfer-Encoding: base64\r\n\r\nAAAA\r\n--b--\r\n");
        await using var session = await StartAsync();

        var page = await session.CallAsync("mail_search");
        var message = await session.CallAsync("mail_read", new { refs = new[] { FirstRef(page) }, headers = true });

        Assert.Contains(marker, message.GetRawText());
        Assert.Equal(1, page.GetProperty("items")[0].GetProperty("attachmentCount").GetInt32());
        Assert.Contains("another address", message.GetProperty("items")[0].GetProperty("notices")[0].GetString());
        Assert.DoesNotContain(marker, WithoutUntrusted(page));
        Assert.DoesNotContain(marker, WithoutUntrusted(message));
        Assert.DoesNotContain(marker, session.Log.ToString());
    }

    private static string WithoutUntrusted(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => string.Concat(element.EnumerateObject().Where(p => p.Name != "untrusted").Select(p => p.Name + WithoutUntrusted(p.Value))),
        JsonValueKind.Array => string.Concat(element.EnumerateArray().Select(WithoutUntrusted)),
        _ => element.ToString(),
    };

    [Fact]
    public async Task Long_text_is_read_in_parts_without_loss_and_within_the_size_limit()
    {
        var text = string.Concat(Enumerable.Range(0, 3000).Select(i => $"{i}🚗ø "));
        Add(1, Simple("Long", text));
        await using var session = await StartAsync();
        var reference = FirstRef(await session.CallAsync("mail_search"));

        var joined = new StringBuilder();
        int? offset = 0;
        while (offset is not null)
        {
            var answer = await session.CallAsync("mail_read", new { refs = new[] { reference }, maxChars = 10000, offset });
            Assert.True(Encoding.UTF8.GetByteCount(answer.GetRawText()) <= 16 * 1024);
            joined.Append(Body(answer).GetString());
            offset = answer.GetProperty("items")[0].TryGetProperty("nextOffset", out var next) ? next.GetInt32() : null;
        }

        Assert.Equal(text.Trim(), joined.ToString());
    }

    [Fact]
    public async Task Large_answers_stay_within_16_KiB()
    {
        for (uint i = 1; i <= 60; i++)
        {
            Add(i, Simple(new string('x', 290), new string('y', 9000), id: $"{i}"));
        }

        await using var session = await StartAsync();
        var page = await session.CallAsync("mail_search", new { limit = 50 });
        var refs = page.GetProperty("items").EnumerateArray().Take(10).Select(i => i.GetProperty("ref").GetString()).ToArray();
        var messages = await session.CallAsync("mail_read", new { refs });

        Assert.True(Encoding.UTF8.GetByteCount(page.GetRawText()) <= 16 * 1024);
        Assert.True(page.TryGetProperty("nextCursor", out _));
        Assert.True(Encoding.UTF8.GetByteCount(messages.GetRawText()) <= 16 * 1024);
        Assert.Equal(10, messages.GetProperty("items").GetArrayLength() + messages.GetProperty("notReturned").GetArrayLength());
    }

    [Fact]
    public async Task Wrong_arguments_are_explained_instead_of_ignored()
    {
        await using var session = await StartAsync();

        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_search", new { sender = "kari" }));
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_search", new { since = "yesterday" }));
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_search", new { cursor = "nonsense" }));
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_search", new { subject = "a\r\nA1 DELETE INBOX" }));
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_read", new { }));
        Assert.Equal("invalid_argument", await session.ErrorAsync("mail_read", new { refs = new[] { "INBOX:1" } }));
        Assert.Equal("folder_not_found", await session.ErrorAsync("mail_search", new { folders = new[] { "Nowhere" } }));
    }

    [Fact]
    public async Task Parallel_calls_share_one_connection()
    {
        Add(1, Simple("One"));
        await using var session = await StartAsync();

        var pages = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => session.CallAsync("mail_search")));

        Assert.All(pages, p => Assert.Equal(["One"], Subjects(p)));
        Assert.Equal(1, _mail.Connections);
    }

    [Fact]
    public async Task Folder_roles_come_from_the_server_first()
    {
        _mail.Folders["Sent"] = new FakeFolder();
        _mail.Folders["Utgående"] = new FakeFolder("\\Sent");
        _mail.Folders.Remove("Utgående");
        _mail.Folders["Outgoing"] = new FakeFolder("\\Sent");
        _mail.Folders["Arkiv"] = new FakeFolder();
        await using var session = await StartAsync();

        var folders = (await session.CallAsync("mail_list_folders", new { account = "work" })).GetProperty("items").EnumerateArray()
            .ToDictionary(f => f.GetProperty("folder").GetString()!, f => f.TryGetProperty("role", out var role) ? role.GetString() : null);

        Assert.Equal("inbox", folders["INBOX"]);
        Assert.Equal("sent", folders["Outgoing"]);
        Assert.Null(folders["Sent"]);
        Assert.Equal("archive", folders["Arkiv"]);
    }
}
