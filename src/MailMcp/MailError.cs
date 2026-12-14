namespace MailMcp;

/// <summary>
/// A failure with a fixed code and fixed advice. Both reach the assistant, so neither may contain mail content,
/// server replies or secrets (SEC-24).
/// </summary>
public sealed class MailError(string code, string nextStep, Exception? cause = null) : Exception(nextStep, cause)
{
    public string Code { get; } = code;
    public string NextStep { get; } = nextStep;

    public static MailError InvalidArgument(string nextStep) => new("invalid_argument", nextStep);

    public static MailError Stale() => new("stale_reference",
        "This message is no longer where it was. Search again to get a new reference.");
}
