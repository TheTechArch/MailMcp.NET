using System.Runtime.Versioning;
using System.Text;
using MailMcp.Accounts;
using MailMcp.Content;
using MailMcp.Mail;
using MailMcp.Policy;

[assembly: SupportedOSPlatform("windows")]
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace MailMcp.Tests;

public sealed class TextExtractorTests
{
    private static ExtractedText Html(string html, bool quoted = false) =>
        TextExtractor.Extract(new MemoryStream(Encoding.UTF8.GetBytes(html)), "8bit", "utf-8", html: true, cut: false, quoted);

    [Theory]
    [InlineData("<p style='display:none'>SECRET</p>")]
    [InlineData("<p style='visibility: hidden'>SECRET</p>")]
    [InlineData("<p style='font-size:0px'>SECRET</p>")]
    [InlineData("<p style='opacity:0'>SECRET</p>")]
    [InlineData("<p style='max-height:0;overflow:hidden'>SECRET</p>")]
    [InlineData("<p style='color:#fff;background-color:#FFF'>SECRET</p>")]
    [InlineData("<p hidden>SECRET</p>")]
    [InlineData("<div style='display:none !important'><b>SECRET</b></div>")]
    public void Hidden_text_is_removed_and_counted(string hidden)
    {
        var result = Html($"<p>Visible</p>{hidden}<!-- SECRET --><style>SECRET</style><script>SECRET</script>");

        Assert.Equal("Visible", result.Text);
        Assert.Equal(1, result.HiddenRemoved);
    }

    [Fact]
    public void Normal_text_inside_a_zero_size_cell_is_kept() =>
        Assert.Equal("Hello", Html("<table><tr><td style='font-size:0'><div style='font-size:14px'>Hello</div></td></tr></table>").Text);

    [Fact]
    public void Real_link_address_is_shown()
    {
        Assert.Equal("My bank <https://evil.example/x>", Html("<a href='https://evil.example/x'>My bank</a>").Text);
        Assert.Equal("https://good.example", Html("<a href='https://good.example/'>https://good.example</a>").Text);
    }

    [Fact]
    public void Deeply_nested_html_does_not_end_the_process() =>
        Assert.NotNull(Html(string.Concat(Enumerable.Repeat("<div>", 50_000)) + "x"));

    [Fact]
    public void Invisible_characters_are_removed_and_counted()
    {
        var text = TextExtractor.RemoveInvisible("a​b‮c﻿\U000E0041d", out var removed);

        Assert.Equal("abcd", text);
        Assert.Equal(5, removed);
    }

    [Theory]
    [InlineData("iso-8859-1", "blåbær")]
    [InlineData("windows-1252", "pris: 10 €")]
    [InlineData("iso-2022-jp", "こんにちは")]
    [InlineData("gb18030", "你好")]
    [InlineData("koi8-r", "привет")]
    [InlineData("utf-8", "Zażółć 🚗")]
    public void Character_sets_are_decoded(string charset, string expected)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoded = Convert.ToBase64String(Encoding.GetEncoding(charset).GetBytes(expected));

        var result = TextExtractor.Extract(new MemoryStream(Encoding.ASCII.GetBytes(encoded)), "base64", charset, html: false, cut: false, includeQuoted: false);

        Assert.Equal(expected, result.Text);
    }

    [Fact]
    public void Quoted_earlier_message_is_left_out_unless_asked_for()
    {
        const string html = "<p>Thanks!</p><div class='gmail_quote'>On 3 Dec 2026, Kari wrote:<blockquote>Old text</blockquote></div>";

        Assert.Equal("Thanks!", Html(html).Text);
        Assert.True(Html(html).QuotedRemoved);
        Assert.Contains("Old text", Html(html, quoted: true).Text);
    }

    [Fact]
    public void Message_that_is_only_a_quotation_is_kept() =>
        Assert.Contains("All there is", Html("<blockquote>All there is</blockquote>").Text);
}

public sealed class MessageRefTests
{
    [Theory]
    [InlineData("INBOX")]
    [InlineData("A:b:1:2")]
    [InlineData("Prosjekt/Blåbær og fløte")]
    [InlineData(" . ")]
    public void Survives_a_round_trip(string folder)
    {
        var reference = new MessageRef("work", "abc234", folder, 7, 42);

        Assert.Equal(reference, MessageRef.Parse(reference.ToString()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("work:INBOX:1:2")]
    [InlineData("work.tag::1:2")]
    [InlineData("work.tag:INBOX:1:0")]
    [InlineData("work.tag:INBOX:-1:2")]
    public void Refuses_anything_else(string? text) =>
        Assert.Equal("invalid_argument", Assert.Throws<MailError>(() => MessageRef.Parse(text)).Code);
}

[SupportedOSPlatform("windows")]
public sealed class VaultTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mailmcp-test-").FullName;
    private readonly Generations _generations = new();

    private sealed class Generations : IGenerationStore
    {
        private long _value;
        public long Get() => Interlocked.Read(ref _value);
        public void Set(long generation) => Interlocked.Exchange(ref _value, generation);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string VaultFile => Path.Combine(_folder, "vault.bin");
    private DpapiVault Vault() => new(_folder, _generations);

    private static Account Sample(string alias) => new()
    {
        Alias = alias, Tag = "abc234", Address = "a@example.com", Host = "mail.example.com", Port = 993, Tls = TlsMode.Implicit,
        UserName = "a", Password = "secret-marker", Capabilities = Capability.Read,
    };

    [Fact]
    public void Saves_encrypted_and_leaves_no_copies()
    {
        Vault().Update(a => [.. a, Sample("work")]);
        Vault().Update(a => [.. a, Sample("private")]);

        Assert.Equal(["work", "private"], Vault().Load().Accounts.Select(a => a.Alias));
        Assert.DoesNotContain("marker", Encoding.UTF8.GetString(File.ReadAllBytes(VaultFile)));
        Assert.Equal(["vault.bin", "vault.lock"], Directory.GetFiles(_folder).Select(f => Path.GetFileName(f)!).Order());
        Assert.DoesNotContain("marker", Sample("work").ToString());
    }

    [Fact]
    public void Confirmed_folders_survive_saving_and_do_not_look_like_a_change()
    {
        Vault().Update(_ => [Sample("work") with
        {
            Capabilities = Capability.Organize, TrashFolder = "Trash", FolderValidity = new FolderMarks { ["Trash"] = 7, ["Sent"] = 8 },
        }]);

        Assert.Equal(["vault.bin", "vault.lock"], Directory.GetFiles(_folder).Select(f => Path.GetFileName(f)!).Order());
        Assert.Equal(Vault().Load().Accounts[0], Vault().Load().Accounts[0]);
        Assert.Equal(Vault().Load().Accounts[0].GetHashCode(), Vault().Load().Accounts[0].GetHashCode());

        var grant = new Gate(Vault()).Demand("work", Capability.Organize);
        grant.Recheck();

        Vault().Update(all => [all[0] with { FolderValidity = new FolderMarks { ["Trash"] = 9, ["Sent"] = 8 } }]);
        Assert.Equal("busy", Assert.Throws<MailError>(grant.Recheck).Code);
    }

    [Fact]
    public void Older_copy_is_refused_until_a_person_accepts_it()
    {
        Vault().Update(_ => [Sample("work")]);
        var old = File.ReadAllBytes(VaultFile);
        Vault().Update(_ => []);

        File.WriteAllBytes(VaultFile, old);

        Assert.Equal("vault_older", Assert.Throws<MailError>(() => Vault().Load()).Code);
        Vault().TrustCurrent();
        Assert.Single(Vault().Load().Accounts);
    }

    [Fact]
    public void Damaged_file_is_an_error_and_is_not_overwritten()
    {
        Vault().Update(_ => [Sample("work")]);
        File.WriteAllText(VaultFile, "damaged");

        Assert.Equal("vault_unreadable", Assert.Throws<MailError>(() => Vault().Load()).Code);
        Assert.Throws<MailError>(() => Vault().Update(a => a));
        Assert.Equal("damaged", File.ReadAllText(VaultFile));
    }

    [Fact]
    public void Generation_is_kept_in_the_registry()
    {
        var key = $@"Software\MailMcp-test-{Guid.NewGuid():N}";
        try
        {
            var store = new RegistryGenerationStore(key);
            Assert.Equal(0, store.Get());
            store.Set(5_000_000_000);
            Assert.Equal(5_000_000_000, new RegistryGenerationStore(key).Get());
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(key, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Simultaneous_changes_are_all_kept()
    {
        Parallel.For(0, 12, i => Vault().Update(a => [.. a, Sample($"n{i}")]));

        Assert.Equal(12, Vault().Load().Accounts.Count);
    }
}
