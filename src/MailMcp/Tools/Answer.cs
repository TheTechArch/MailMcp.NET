using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Protocol;

namespace MailMcp.Tools;

internal static class Answer
{
    public static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The same JSON as structured content and as text, because clients differ in which one they use.</summary>
    public static CallToolResult Json(object value)
    {
        var element = JsonSerializer.SerializeToElement(value, Options);
        return new CallToolResult
        {
            StructuredContent = element,
            Content = [new TextContentBlock { Text = JsonSerializer.Serialize(element, Options) }],
        };
    }

    public static CallToolResult Error(string code, string nextStep)
    {
        var result = Json(new { errors = new[] { new { code, nextStep } } });
        result.IsError = true;
        return result;
    }
}

/// <summary>Keeps an answer within 16 KiB of JSON (NFR-PERF-04), with room for the cursor and errors.</summary>
internal sealed class Budget
{
    private const int Limit = 16 * 1024;
    private int _left = Limit - 3 * 1024;

    public bool Fits(object item)
    {
        var size = JsonSerializer.SerializeToUtf8Bytes(item, Answer.Options).Length + 1;
        if (size > _left)
        {
            return false;
        }

        _left -= size;
        return true;
    }
}
