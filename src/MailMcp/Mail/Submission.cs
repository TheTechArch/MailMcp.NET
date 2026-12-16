using System.Net.Security;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MailMcp.Accounts;
using MailMcp.Policy;
using MimeKit;

namespace MailMcp.Mail;

/// <param name="Reason">Why it was not sent, or why it is uncertain. Null when it was accepted.</param>
/// <param name="PasswordRefused">The server refused the sign-in itself, so trying again soon could lock the account.</param>
internal sealed record SubmissionResult(SendState State, MailError? Reason, bool PasswordRefused = false);

/// <summary>Hands one message to the outgoing server, over a connection of its own (SEC-25).</summary>
internal static class Submission
{
    /// <summary>Connects and signs in, and sends nothing. For testing the settings.</summary>
    public static async Task CheckAsync(Account account, RemoteCertificateValidationCallback? checkForTests, CancellationToken ct)
    {
        var (client, traffic) = await OpenAsync(account, checkForTests, ct);
        client.Dispose();
        await traffic.DisposeAsync();
    }

    /// <param name="recipients">The ones the user approved. They, and not the headers, decide who gets the message.</param>
    /// <param name="check">Runs before the password, before the recipients and before the message itself are handed over.</param>
    public static async Task<SubmissionResult> SendAsync(
        Account account, MimeMessage message, int size, IReadOnlyList<MailboxAddress> recipients, Action check,
        RemoteCertificateValidationCallback? checkForTests, CancellationToken ct)
    {
        var sender = SenderAddress(account);
        var request = new Request(message, new MailboxAddress("", sender), recipients, check);
        try
        {
            var (client, traffic) = await OpenAsync(account, checkForTests, ct, check);
            await using (traffic)
            using (client)
            {
                if (client.MaxSize > 0 && size > client.MaxSize)
                {
                    return NotSent("too_large", "The email is larger than the outgoing mail server accepts. The draft is kept.");
                }

                check();
                await client.SendAsync(Outgoing.Format, request, ct);
                return new(SendState.Accepted, null);
            }
        }
        catch (Exception) when (request.Completed)
        {
            return new(SendState.Accepted, null);
        }
        catch (SmtpCommandException e) when (!request.Started || (int)e.StatusCode is >= 400 and < 600)
        {
            // The server's own text may hold addresses, so it stays out of the answer.
            return e.ErrorCode switch
            {
                SmtpErrorCode.RecipientNotAccepted => NotSent("recipient_refused", "The outgoing mail server refused a recipient, so nobody got the email. The address may be wrong. The draft is kept.", e),
                SmtpErrorCode.SenderNotAccepted => NotSent("sender_refused", "The outgoing mail server does not let this account send from its address. The draft is kept.", e),
                _ => NotSent("server_refused", "The outgoing mail server refused the email. The draft is kept.", e),
            };
        }
        catch (ServiceNotAuthenticatedException e)
        {
            // Code 530, also as the answer to the message: a clear refusal.
            return new(SendState.NotSent, SignInRefused(account, e));
        }
        catch (Exception e) when (request.Started)
        {
            return new(SendState.Unknown, new MailError("unknown_outcome",
                "The connection was lost while the email was handed over, so it may have been sent. It is not sent again. Ask the user to look in Sent, or to ask the recipient.", e));
        }
        catch (MailError e)
        {
            return new(SendState.NotSent, e);
        }
        catch (AuthenticationException e)
        {
            return new(SendState.NotSent, SignInRefused(account, e), PasswordRefused: e is not MethodRefusedException);
        }
        catch (OperationCanceledException e)
        {
            return NotSent("timeout", "The outgoing mail server did not answer in time. The draft is kept.", e);
        }
        catch (Exception e)
        {
            return NotSent("network", "The connection to the outgoing mail server was lost before the email was handed over. The draft is kept.", e);
        }
    }

    /// <summary>Checked before the user is asked, too.</summary>
    internal static string SenderAddress(Account account) =>
        new MailboxAddress("", account.Address).GetAddress(idnEncode: true) is var address && address.All(char.IsAscii) ? address
            : throw new MailError("sender_refused", "The account's address has letters other than a-z before the @, and not every mail server takes that. The draft is kept, and the user can send it in their mail program.");

    internal static MailError SignInRefused(Account account, Exception? cause) => new("auth_required",
        $"The outgoing mail server refused the sign-in. The draft is kept. The user can check the settings in a terminal with: mailmcp account allow {account.Alias} send", cause);

    private static async Task<(Client, LimitedStream)> OpenAsync(Account account, RemoteCertificateValidationCallback? checkForTests, CancellationToken ct, Action? beforeSignIn = null)
    {
        if (account.Outgoing is not { } server)
        {
            throw new MailError("no_outgoing_server", $"No outgoing mail server is set. The user can set it in a terminal with: mailmcp account allow {account.Alias} send");
        }

        // Without a name of its own, the library tells the server this computer's address in the local network.
        var replies = new ReplyCode();
        return await SecureConnection.OpenAsync(new Client(replies) { LocalDomain = "[127.0.0.1]" }, "SMTP", server.Host, server.Port, server.Tls,
            server.UserName ?? account.UserName, server.UserName is null ? account.Password : server.Password ?? "", checkForTests, ct, beforeSignIn, replies);
    }

    private static SubmissionResult NotSent(string code, string nextStep, Exception? cause = null) =>
        new(SendState.NotSent, new MailError(code, nextStep, cause));

    private sealed class Client(ReplyCode replies) : SmtpClient(replies)
    {
        /// <summary>The message is in its final form already. Any change now would not be what the user approved.</summary>
        protected override void Prepare(FormatOptions options, MimeMessage message, EncodingConstraint constraint, int maxLineLength)
        {
        }
    }

    /// <summary>Notes how far it came, because that decides whether the email may have gone out.</summary>
    private sealed class Request(MimeMessage message, MailboxAddress sender, IEnumerable<MailboxAddress> recipients, Action check) : SendRequest(message, sender, recipients)
    {
        public bool Started { get; private set; }
        public bool Completed { get; private set; }

        /// <summary>The server has accepted the recipients and waits for the message. Stopping here sends nothing.</summary>
        public override void OnStarted(IMailTransport transport)
        {
            check();
            Started = true;
        }

        public override void OnCompleted(IMailTransport transport, SendResult result) => Completed = true;
    }
}
