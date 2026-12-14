using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using MailMcp.Accounts;
using MailMcp.Policy;

namespace MailMcp.Mail;

/// <summary>
/// One IMAP connection per account, and a second one for saving files, each used by one operation at a time. MailKit clients cannot run commands in parallel,
/// so calls for the same account wait for each other. A connection that failed or was interrupted is never reused.
/// </summary>
public sealed class Connections : IAsyncDisposable
{
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RefusedPause = TimeSpan.FromMinutes(5);

    private readonly Dictionary<string, Slot> _slots = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly Gate? _gate;
    private readonly Task _cleaning;

    /// <summary>Tests trust the certificate of their own server here. Nothing else may set it.</summary>
    internal RemoteCertificateValidationCallback? CertificateCheckForTests { get; init; }

    public Connections(Gate? gate = null)
    {
        _gate = gate;
        _cleaning = CleanAsync();
    }

    /// <summary>
    /// Runs an operation. A connection that turns out to be dead is replaced once, so the operation can run twice and
    /// must allow for that.
    /// </summary>
    /// <param name="files">Uses the second connection, so that saving a large file does not hold up reading.</param>
    public async Task<T> RunAsync<T>(
        Grant grant, Func<ImapClient, CancellationToken, Task<T>> operation, CancellationToken ct, bool files = false)
    {
        var account = grant.Account;
        var slot = SlotFor(files ? account.Tag + "/files" : account.Tag);
        await slot.Turn.WaitAsync(ct);
        try
        {
            if (slot.Account != account)
            {
                slot.Close();
                slot.RefusedAt = null;
                slot.Account = account;
            }

            if (slot.RefusedAt is { } refused && DateTime.UtcNow - refused < RefusedPause)
            {
                throw SignInRefused(null);
            }

            while (true)
            {
                grant.Recheck();
                var reused = slot.Client is { IsConnected: true, IsAuthenticated: true };
                try
                {
                    if (!reused)
                    {
                        slot.Close();
                        (slot.Client, slot.Traffic) = await ConnectAsync(account, ct);
                    }

                    slot.Traffic!.Restart(files ? LimitedStream.FileLimit : LimitedStream.Limit);
                    return await operation(slot.Client!, ct);
                }
                catch (CommandException e)
                {
                    // The server's own text stays out of every message we show.
                    throw new MailError("server_refused", "The mail server refused the request. Try again later.", e);
                }
                catch (Exception e) when (e is IOException or SocketException or ProtocolException or ServiceNotConnectedException)
                {
                    var tooLarge = slot.Traffic?.Exceeded == true;
                    slot.Close();
                    if (tooLarge)
                    {
                        throw new MailError("too_large", "The mail server sent more data than is allowed for one call.", e);
                    }

                    if (!reused)
                    {
                        throw new MailError("network", "The connection to the mail server was lost. Try again.", e);
                    }
                }
                catch (AuthenticationException e)
                {
                    // Repeated attempts with a wrong password can lock the account.
                    slot.RefusedAt = DateTime.UtcNow;
                    slot.Close();
                    throw SignInRefused(e);
                }
                catch (Exception e) when (e is not MailError)
                {
                    slot.Close();
                    throw;
                }
            }
        }
        finally
        {
            slot.LastUsed = DateTime.UtcNow;
            slot.Turn.Release();
        }
    }

    private async Task<(ImapClient, LimitedStream)> ConnectAsync(Account account, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(account.Host, account.Port, ct);
        }
        catch (SocketException e)
        {
            socket.Dispose();
            throw new MailError("network", "The mail server could not be reached. Check the server name, port and network.", e);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        var traffic = new LimitedStream(new NetworkStream(socket, ownsSocket: true));
        var client = new ImapClient { CheckCertificateRevocation = CertificateCheckForTests is null };
        var revocationUnavailable = false;
        var signingIn = false;
        client.ServerCertificateValidationCallback = (sender, certificate, chain, errors) =>
        {
            if (CertificateCheckForTests is { } check)
            {
                return check(sender, certificate, chain, errors);
            }

            revocationUnavailable = errors == SslPolicyErrors.RemoteCertificateChainErrors
                && chain is { ChainStatus.Length: > 0 }
                && chain.ChainStatus.All(s => (s.Status & ~(X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation)) == 0);
            return errors == SslPolicyErrors.None;
        };

        try
        {
            // Never SecureSocketOptions.Auto or StartTlsWhenAvailable: both can fall back to plaintext (SEC-07).
            var security = account.Tls == TlsMode.Implicit ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
            await client.ConnectAsync(traffic, account.Host, account.Port, security, ct);
            if (!client.IsSecure)
            {
                throw new MailError("tls_failed", "The connection is not encrypted, so the password was not sent.");
            }

            client.AuthenticationMechanisms.Remove("XOAUTH2");
            client.AuthenticationMechanisms.Remove("OAUTHBEARER");
            signingIn = true;
            await client.AuthenticateAsync(account.UserName, account.Password, ct);
            return (client, traffic);
        }
        catch (Exception e)
        {
            client.Dispose();
            await traffic.DisposeAsync();
            if (signingIn)
            {
                // A server that offers no usable sign-in method is reported like a refused sign-in.
                if (e is NotSupportedException)
                {
                    throw SignInRefused(e);
                }

                throw;
            }

            if (e is SslHandshakeException && revocationUnavailable)
            {
                throw new MailError("revocation_unavailable",
                    "The certificate's revocation status could not be checked, so the password was not sent. Try again later.", e);
            }

            if (e is SslHandshakeException or NotSupportedException)
            {
                throw new MailError("tls_failed",
                    "No trusted encrypted connection could be made, so the password was not sent. Check that the server name is the one your mail host gives for IMAP, and the port and encryption type.", e);
            }

            throw;
        }
    }

    private Slot SlotFor(string tag)
    {
        lock (_slots)
        {
            if (!_slots.TryGetValue(tag, out var slot))
            {
                _slots[tag] = slot = new Slot();
            }

            return slot;
        }
    }

    /// <summary>Closes connections that are idle or whose account was removed, also when no call arrives.</summary>
    private async Task CleanAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token))
            {
                IReadOnlyList<Account>? valid = null;
                try
                {
                    valid = _gate?.Accounts();
                }
                catch (MailError)
                {
                    valid = [];
                }

                List<Slot> slots;
                lock (_slots)
                {
                    slots = [.. _slots.Values];
                }

                foreach (var slot in slots)
                {
                    if (!slot.Turn.Wait(0))
                    {
                        continue;
                    }

                    var gone = valid is not null && slot.Account is { } account && !valid.Contains(account);
                    if (gone || DateTime.UtcNow - slot.LastUsed > IdleLimit)
                    {
                        slot.Close();
                        slot.Account = null;
                    }

                    slot.Turn.Release();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _cleaning;
        foreach (var slot in _slots.Values)
        {
            slot.Close();
        }

        _stop.Dispose();
    }

    private static MailError SignInRefused(Exception? cause) => new("auth_required",
        "The mail server refused the sign-in. The password may be wrong or expired, the host may need an app password, or IMAP may be switched off. The user can check it in a terminal with: mailmcp account test",
        cause);

    private sealed class Slot
    {
        public SemaphoreSlim Turn { get; } = new(1);
        public Account? Account { get; set; }
        public ImapClient? Client { get; set; }
        public LimitedStream? Traffic { get; set; }
        public DateTime LastUsed { get; set; } = DateTime.UtcNow;
        public DateTime? RefusedAt { get; set; }

        public void Close()
        {
            Client?.Dispose();
            Traffic?.Dispose();
            (Client, Traffic) = (null, null);
        }
    }
}
