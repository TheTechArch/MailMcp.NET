using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace MailMcp.Accounts;

public sealed record VaultData(long Generation, IReadOnlyList<Account> Accounts)
{
    public static readonly VaultData Empty = new(0, []);
}

public interface IVault
{
    /// <summary>Reads the current state. An unreadable or older vault is an error, never an empty one.</summary>
    VaultData Load();

    /// <summary>Changes the accounts under a lock shared by all processes, then reads the result back.</summary>
    void Update(Func<IReadOnlyList<Account>, IReadOnlyList<Account>> change);

    /// <summary>Accepts a vault that is older than the last one saved. Only for a person at the terminal.</summary>
    void TrustCurrent();
}

/// <summary>Remembers the newest generation outside ordinary files, so an older vault can be recognized.</summary>
public interface IGenerationStore
{
    long Get();
    void Set(long generation);
}

[SupportedOSPlatform("windows")]
public sealed class RegistryGenerationStore(string keyPath = @"Software\MailMcp") : IGenerationStore
{

    public long Get()
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        return key?.GetValue("VaultGeneration") is long value ? value : 0;
    }

    public void Set(long generation)
    {
        using var key = Registry.CurrentUser.CreateSubKey(keyPath);
        key.SetValue("VaultGeneration", generation, RegistryValueKind.QWord);
    }
}

/// <summary>
/// Accounts in one file, encrypted by Windows for the current user (DPAPI). Other programs of the same user can
/// decrypt it; see residual risk 1 in docs/architecture/threat-model.md.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiVault(string folder, IGenerationStore generations) : IVault
{
    private static readonly byte[] Purpose = "MailMcp vault v1"u8.ToArray();

    private readonly string _path = Path.Combine(folder, "vault.bin");
    private readonly string _lockPath = Path.Combine(folder, "vault.lock");

    /// <summary>
    /// Asks Windows for the profile folder instead of reading an environment variable (SEC-03). The profile root is
    /// used because packaged desktop apps see a private copy of AppData.
    /// </summary>
    public static DpapiVault ForCurrentUser() => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mailmcp"),
        new RegistryGenerationStore());

    public VaultData Load()
    {
        var data = Read();
        if (File.Exists(_path) && data.Generation < generations.Get())
        {
            throw new MailError("vault_older",
                "The saved accounts are older than the last change made, so they are not used. If you restored a backup yourself, run: mailmcp vault trust-current");
        }

        return data;
    }

    public void Update(Func<IReadOnlyList<Account>, IReadOnlyList<Account>> change)
    {
        Directory.CreateDirectory(folder);
        using var held = AcquireLock();
        Save(change(Load().Accounts));
    }

    public void TrustCurrent()
    {
        Directory.CreateDirectory(folder);
        using var held = AcquireLock();
        Save(Read().Accounts);
    }

    private VaultData Read()
    {
        byte[] encrypted;
        try
        {
            encrypted = File.ReadAllBytes(_path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return VaultData.Empty;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw Unreadable(e);
        }

        try
        {
            var plain = ProtectedData.Unprotect(encrypted, Purpose, DataProtectionScope.CurrentUser);
            try
            {
                return JsonSerializer.Deserialize<VaultData>(plain) ?? throw new JsonException();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            throw Unreadable(e);
        }
    }

    private void Save(IReadOnlyList<Account> accounts)
    {
        var current = File.Exists(_path) ? Read().Generation : 0;
        var data = new VaultData(Math.Max(current, generations.Get()) + 1, accounts);
        var plain = JsonSerializer.SerializeToUtf8Bytes(data);
        var encrypted = ProtectedData.Protect(plain, Purpose, DataProtectionScope.CurrentUser);
        CryptographicOperations.ZeroMemory(plain);

        var temporary = _path + ".new";
        var previous = _path + ".old";
        using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(encrypted);
            file.Flush(flushToDisk: true);
        }

        if (File.Exists(_path))
        {
            File.Replace(temporary, _path, previous);
        }
        else
        {
            File.Move(temporary, _path);
        }

        var saved = Read();
        if (saved.Generation != data.Generation || !saved.Accounts.SequenceEqual(accounts))
        {
            throw new MailError("vault_unreadable",
                $"The accounts could not be saved correctly. The previous version is in {previous}.");
        }

        generations.Set(data.Generation);

        // It may hold a password or permission that was just removed, so it must not stay behind.
        File.Delete(previous);
    }

    private FileStream AcquireLock()
    {
        var giveUp = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try
            {
                return new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < giveUp)
            {
                Thread.Sleep(50);
            }
            catch (IOException)
            {
                throw new MailError("vault_busy", "Another mailmcp command is changing the accounts. Try again.");
            }
        }
    }

    private static MailError Unreadable(Exception cause) => new("vault_unreadable",
        "The saved accounts could not be read. They are encrypted for the Windows user who created them.", cause);
}
