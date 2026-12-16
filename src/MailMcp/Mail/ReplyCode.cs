using MailKit;
using MailKit.Security;

namespace MailMcp.Mail;

/// <summary>
/// Remembers the code of the outgoing server's latest reply, and nothing else of what is said. The library reports every
/// refused sign-in in the same way, but only some of them are about the password.
/// </summary>
internal sealed class ReplyCode : IProtocolLogger
{
    private int _position;
    private int _reading;

    public int Latest { get; private set; }

    /// <summary>The server does not take this way of signing in. That says nothing about the password.</summary>
    public bool RefusesMethod => Latest is 504 or 534;

    public IAuthenticationSecretDetector? AuthenticationSecretDetector { get; set; }

    public void LogConnect(Uri uri)
    {
    }

    public void LogClient(byte[] buffer, int offset, int count)
    {
    }

    /// <summary>A reply can arrive in pieces.</summary>
    public void LogServer(byte[] buffer, int offset, int count)
    {
        foreach (var b in buffer.AsSpan(offset, count))
        {
            if (b == '\n')
            {
                (_position, _reading) = (0, 0);
                continue;
            }

            if (_position < 3 && char.IsAsciiDigit((char)b))
            {
                _reading = (_reading * 10) + (b - '0');
                Latest = _position == 2 ? _reading : Latest;
            }

            _position++;
        }
    }

    public void Dispose()
    {
    }
}

/// <summary>A refused sign-in that is not about the password, so trying again cannot lock the account.</summary>
internal sealed class MethodRefusedException(Exception cause) : AuthenticationException("The way of signing in was refused.", cause);
