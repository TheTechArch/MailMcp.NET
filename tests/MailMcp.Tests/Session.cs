using System.IO.Pipelines;
using System.Text.Json;
using MailMcp.Accounts;
using MailMcp.Mail;
using MailMcp.Policy;
using MailMcp.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace MailMcp.Tests;

public sealed class MemoryVault : IVault
{
    public List<Account> Accounts { get; } = [];
    
    /// <summary>New objects every time, as from the real vault. Otherwise a field that is compared by reference looks fine here.</summary>
    public VaultData Load() => JsonSerializer.Deserialize<VaultData>(JsonSerializer.SerializeToUtf8Bytes(new VaultData(1, Accounts)))!;

    public void Update(Func<IReadOnlyList<Account>, IReadOnlyList<Account>> change)
    {
        var changed = change([.. Accounts]);
        Accounts.Clear();
        Accounts.AddRange(changed);
    }

    public void TrustCurrent()
    {
    }
}

public sealed class MemoryGenerations : IGenerationStore
{
    private long _value;
    public long Get() => _value;
    public void Set(long generation) => _value = generation;
}

/// <summary>A real MCP client and our server, joined by pipes, with the fake mail server behind it.</summary>
public sealed class Session : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Connections _connections;
    private readonly Task _server;

    public MemoryVault Vault { get; }
    public McpClient Client { get; private set; } = null!;
    public StringWriter Log { get; } = new();

    private Session(MemoryVault vault, Stream input, Stream output, bool trustTestCertificate, string journalFolder, SendLog? sendLog)
    {
        Vault = vault;
        var gate = new Gate(vault);
        _connections = new Connections(gate) { CertificateCheckForTests = trustTestCertificate ? (_, _, _, _) => true : null };
        _server = Server.RunAsync(new StreamServerTransport(input, output, "mailmcp"), gate, _connections, new Journal(journalFolder), sendLog ?? new SendLog(journalFolder, new MemoryGenerations()), Log, _stop.Token);
    }

    public static Account AccountFor(FakeImapServer server, string alias = "work") => new()
    {
        Alias = alias, Tag = Account.NewTag(), Address = $"{alias}@example.com", Host = "127.0.0.1", Port = server.Port,
        Tls = TlsMode.Implicit, UserName = server.User, Password = server.Password, Capabilities = Capability.Read,
    };

    public static async Task<Session> StartAsync(IEnumerable<Account> accounts, bool trustTestCertificate = true, string? journalFolder = null, SendLog? sendLog = null, McpClientOptions? client = null)
    {
        var vault = new MemoryVault();
        vault.Accounts.AddRange(accounts);
        Pipe toServer = new(), toClient = new();
        var session = new Session(vault, toServer.Reader.AsStream(), toClient.Writer.AsStream(), trustTestCertificate, journalFolder ?? Path.Combine(Path.GetTempPath(), "mailmcp-no-journal"), sendLog);
        session.Client = await McpClient.CreateAsync(
            new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()),
            client,
            cancellationToken: TestContext.Current.CancellationToken);
        return session;
    }

    public Task<CallToolResult> RawAsync(string tool, object? arguments = null)
    {
        var map = JsonSerializer.SerializeToElement(arguments ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        return Client.CallToolAsync(tool, map, cancellationToken: TestContext.Current.CancellationToken).AsTask();
    }

    public async Task<JsonElement> CallAsync(string tool, object? arguments = null)
    {
        var result = await RawAsync(tool, arguments);
        var text = ((TextContentBlock)result.Content[0]).Text;
        Assert.False(result.IsError == true, text);
        Assert.Equal(text.Length, JsonSerializer.Serialize(result.StructuredContent!.Value, Answer.Options).Length);
        return JsonDocument.Parse(text).RootElement;
    }

    public async Task<string> ErrorAsync(string tool, object? arguments = null)
    {
        var result = await RawAsync(tool, arguments);
        var text = ((TextContentBlock)result.Content[0]).Text;
        Assert.True(result.IsError == true, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("errors")[0].GetProperty("code").GetString()!;
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await _stop.CancelAsync();
        try
        {
            await _server;
        }
        catch (OperationCanceledException)
        {
        }

        await _connections.DisposeAsync();
        _stop.Dispose();
    }
}
