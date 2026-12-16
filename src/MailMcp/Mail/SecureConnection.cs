using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using MailKit;
using MailKit.Security;
using MailMcp.Accounts;

namespace MailMcp.Mail;

/// <summary>Opens an encrypted connection and signs in, in the same way for reading and for sending (SEC-07).</summary>
internal static class SecureConnection
{
    /// <param name="protocol">For the advice when it fails.</param>
    /// <param name="replies">For an outgoing server: what the client was made with.</param>
    /// <param name="beforeSignIn">Runs when the connection is encrypted, immediately before the password is sent.</param>
    public static async Task<(T, LimitedStream)> OpenAsync<T>(
        T client, string protocol, string host, int port, TlsMode tls, string userName, string password,
        RemoteCertificateValidationCallback? checkForTests, CancellationToken ct, Action? beforeSignIn = null, ReplyCode? replies = null) where T : MailService
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(host, port, ct);
        }
        catch (SocketException e)
        {
            socket.Dispose();
            client.Dispose();
            throw new MailError("network", "The mail server could not be reached. Check the server name, port and network.", e);
        }
        catch
        {
            socket.Dispose();
            client.Dispose();
            throw;
        }

        var traffic = new LimitedStream(new NetworkStream(socket, ownsSocket: true));
        client.CheckCertificateRevocation = checkForTests is null;
        var revocationUnavailable = false;
        var signingIn = false;
        client.ServerCertificateValidationCallback = (sender, certificate, chain, errors) =>
        {
            if (checkForTests is { } check)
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
            var security = tls == TlsMode.Implicit ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
            await client.ConnectAsync(traffic, host, port, security, ct);
            if (!client.IsSecure)
            {
                throw new MailError("tls_failed", "The connection is not encrypted, so the password was not sent.");
            }

            beforeSignIn?.Invoke();
            signingIn = true;

            client.AuthenticationMechanisms.Remove("XOAUTH2");
            client.AuthenticationMechanisms.Remove("OAUTHBEARER");

            // Given only a name and a password, the library tries every method in turn, and an outgoing server may count
            // each as a wrong password. The connection is encrypted, so the plain methods are safe.
            var methods = client.AuthenticationMechanisms;
            if (replies is not null && (methods.Contains("PLAIN") ? "PLAIN" : methods.Contains("LOGIN") ? "LOGIN" : null) is { } method)
            {
                try
                {
                    await client.AuthenticateAsync(method == "PLAIN" ? new SaslMechanismPlain(userName, password) : new SaslMechanismLogin(userName, password), ct);
                    return (client, traffic);
                }
                catch (AuthenticationException) when (replies.RefusesMethod && methods.Count > 1)
                {
                    methods.Remove(method);
                }
            }

            await client.AuthenticateAsync(userName, password, ct);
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

                if (e is AuthenticationException && replies?.RefusesMethod == true)
                {
                    throw new MethodRefusedException(e);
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
                    $"No trusted encrypted connection could be made, so the password was not sent. Check that the server name is the one your mail host gives for {protocol}, and the port and encryption type.", e);
            }

            throw;
        }
    }

    public static MailError SignInRefused(Exception? cause) => new("auth_required",
        "The mail server refused the sign-in. The password may be wrong or expired, the host may need an app password, or IMAP may be switched off. The user can check it in a terminal with: mailmcp account test",
        cause);
}
