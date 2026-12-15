using MailMcp.Mail;

namespace MailMcp.Tools;

/// <summary>The answer to a change. Also used before a move, to find out whether its answer will fit.</summary>
internal static class ChangeReport
{
    public static object Build(IReadOnlyList<Change> changes, string? target) => new
    {
        movedTo = target,
        done = changes.Count(c => c.Outcome == "done"),
        failed = changes.Count(c => c.Outcome == "failed"),
        uncertain = changes.Count(c => c.Outcome is not ("done" or "failed")),
        items = changes.Select(c => new
        {
            @ref = c.Ref.ToString(),
            outcome = c.Outcome,
            code = c.Reason?.Code,
            newRef = c.NewRef,
            previous = c.Previous is { } p ? new { read = p.Read, flagged = p.Flagged } : null,
        }),

        // Each explanation once, because many emails can have the same.
        explanations = changes.Any(c => c.Reason is not null)
            ? changes.Where(c => c.Reason is not null).DistinctBy(c => c.Reason!.Code).ToDictionary(c => c.Reason!.Code, c => c.Reason!.NextStep)
            : null,
    };
}
