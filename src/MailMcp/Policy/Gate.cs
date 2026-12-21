using MailMcp.Accounts;
using MailMcp.Mail;

namespace MailMcp.Policy;

/// <summary>
/// Proof that a capability was checked. <c>Mail</c> opens connections only for a grant, so a tool cannot forget the
/// check.
/// </summary>
public sealed class Grant
{
    private readonly Func<Account>? _current;

    internal Grant(Account account, Func<Account>? current = null) => (Account, _current) = (account, current);

    internal Account Account { get; }

    /// <summary>
    /// Checks again. A call may have waited for a connection, and the user may have changed the account meanwhile.
    /// </summary>
    internal void Recheck()
    {
        if (_current is null)
        {
            return;
        }

        var now = _current();
        if (now.Tag != Account.Tag)
        {
            throw MailError.Stale();
        }

        if (now with { Capabilities = Account.Capabilities } != Account)
        {
            throw new MailError("busy", "The account's settings have just been changed. Try again.");
        }
    }
}

/// <summary>
/// Decides whether an account may be used. The vault is read for every call, so removing an account or a permission
/// works without restarting the server (FR-ACC-07).
/// </summary>
public sealed class Gate(IVault vault, string? onlyAccount = null)
{
    public IReadOnlyList<Account> Accounts() =>
        [.. vault.Load().Accounts.Where(a => onlyAccount is null || a.Alias == onlyAccount)];

    /// <summary>Also those this process may not use, because no two may share certain folders.</summary>
    internal IReadOnlyList<Account> AllAccounts() => vault.Load().Accounts;

    public Grant Demand(string? alias, Capability capability)
    {
        var accounts = Accounts();
        var account = accounts.FirstOrDefault(a => a.Alias == alias) ?? throw Unknown(accounts);
        return account.Capabilities.HasFlag(capability)
            ? new Grant(account, () => Demand(alias, capability).Account)
            : throw new MailError("not_permitted", $"The account {account.Alias} does not allow this. The user can allow it in a terminal with: mailmcp account allow {account.Alias} {capability.ToString().ToLowerInvariant()}");
    }

    /// <summary>Also refuses a reference from an account that was removed and added again.</summary>
    public Grant Demand(MessageRef reference, Capability capability)
    {
        var grant = Demand(reference.Alias, capability);
        return grant.Account.Tag == reference.Tag ? grant : throw MailError.Stale();
    }

    /// <summary>
    /// The user typed this address in the question about sending. Only for the account that was asked about, only
    /// while it may still send, and only while the other recipients of the email are still allowed.
    /// </summary>
    /// <returns>False when another recipient is no longer allowed. Nothing is changed then.</returns>
    internal bool AllowRecipient(Account account, string address, IReadOnlyList<string> others)
    {
        var allowed = true;
        vault.Update(accounts =>
        {
            var now = accounts.FirstOrDefault(a => a.Tag == account.Tag && a.Capabilities.HasFlag(Capability.Send)) ?? throw MailError.Stale();
            allowed = others.All(o => now.AllowedRecipients?.Allows(o) == true);
            return !allowed || now.AllowedRecipients?.Allows(address) == true ? accounts
                : [.. accounts.Select(a => a.Tag == account.Tag ? a with { AllowedRecipients = [.. a.AllowedRecipients ?? [], address.ToLowerInvariant()] } : a)];
        });
        return allowed;
    }

    /// <summary>Only the command line asks for this, to test settings that are not saved yet.</summary>
    internal static Grant ForConnectionTest(Account account) => new(account);

    /// <summary>
    /// Search words are sent to every provider searched, so with several accounts they must be named (FR-ACC-08).
    /// </summary>
    public IReadOnlyList<string> Choose(IReadOnlyList<string>? requested)
    {
        if (requested is { Count: > 0 })
        {
            return [.. requested.Distinct()];
        }

        var readable = Accounts().Where(a => a.Capabilities.HasFlag(Capability.Read)).ToList();
        return readable.Count == 1
            ? [readable[0].Alias]
            : throw MailError.InvalidArgument(
                $"Name the accounts to search. Available: {string.Join(", ", readable.Select(a => a.Alias))}.");
    }

    private static MailError Unknown(IReadOnlyList<Account> accounts) => MailError.InvalidArgument(accounts.Count == 0
        ? "No account is set up. The user can add one in a terminal with: mailmcp account add"
        : $"Unknown account. Available: {string.Join(", ", accounts.Select(a => a.Alias))}.");
}
