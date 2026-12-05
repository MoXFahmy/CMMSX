using System.Text.Json.Nodes;
using FourC.Cmms.Core.Ai;

namespace FourC.Cmms.Api.Features.Ai;

/// <summary>How hard Claude thinks: light for reports, deeper for diagnoses.</summary>
public enum AiEffort { Low, Medium }

/// <summary>
/// One question to Claude. <see cref="Instructions"/> (stable) and <see cref="SharedContext"/> (the organization's lists) come first
/// and are cached; <see cref="Prompt"/> is this call's own material. The answer follows <see cref="Schema"/> (JSON schema).
/// <see cref="Images"/> (optional) go to Claude before the prompt text; they are never logged or stored by the AI code.
/// <see cref="Documents"/> (0.39.0, optional) go first of all, before the images: PDFs (an OEM manual), never logged or stored by the AI code either.
/// <see cref="Timeout"/> (0.39.0) makes it a long ask: streamed, no SDK retry, and this limit for the whole call instead of the server's 45 s.
/// </summary>
public sealed record AiAsk(AiFeature Feature, string Instructions, string SharedContext, string Prompt, JsonObject Schema, AiEffort Effort, int MaxTokens,
    IReadOnlyList<AiImage>? Images = null, IReadOnlyList<AiDocument>? Documents = null, TimeSpan? Timeout = null);

/// <summary>A photo sent with a question: its bytes and media type (image/jpeg, image/png or image/webp). The bytes stay out of ToString.</summary>
public sealed record AiImage(byte[] Data, string MediaType)
{
    public override string ToString() => $"AiImage({MediaType}, {Data.Length} bytes)";
}

/// <summary>A document sent with a question (0.39.0): a PDF's bytes and its media type (application/pdf). The bytes stay out of ToString.</summary>
public sealed record AiDocument(byte[] Data, string MediaType)
{
    public override string ToString() => $"AiDocument({MediaType}, {Data.Length} bytes)";
}

/// <summary>
/// Claude's answer: the JSON (null when it refused or was cut off), the model that answered and the tokens it used. <see cref="CutOff"/> (0.39.0):
/// the answer stopped at the token limit (stop reason <c>max_tokens</c>), so there is no usable JSON; the tokens were still billed.
/// </summary>
public sealed record AiReply(bool Refused, string? Json, string Model, int InputTokens, int OutputTokens, int CacheReadTokens, int CacheWriteTokens,
    bool CutOff = false);

/// <summary>Claude couldn't be reached or didn't answer (time-out, network, API error). Not counted against the allowance.</summary>
public class AiUnavailableException(string reason, Exception? inner = null) : Exception(reason, inner);

/// <summary>
/// Claude's API refused the request itself (0.32.0): an answer in the 4xx range other than 408 (time-out) and 429 (too many requests), for
/// example a photo over the API's size limit. The same request gets the same answer, so trying it again is no use. A kind of
/// <see cref="AiUnavailableException"/>, so every feature handles it as before (not counted, "didn't answer"); nameplate readings fail at once.
/// 0.39.0: <see cref="ApiStatus"/> and <see cref="ApiMessage"/> are the API's HTTP status and its error message, when known (a manual reading tells
/// "too long" from "unreadable" by them).
/// </summary>
public sealed class AiRequestRefusedException(string reason, Exception? inner = null, int? apiStatus = null, string? apiMessage = null)
    : AiUnavailableException(reason, inner)
{
    public int? ApiStatus { get; } = apiStatus;
    public string? ApiMessage { get; } = apiMessage;
}

/// <summary>The one way the server talks to Claude; tests replace it with a fake and never call Anthropic.</summary>
public interface IAiClient
{
    /// <summary>The server has a key.</summary>
    bool Configured { get; }
    Task<AiReply> AskAsync(AiAsk ask, CancellationToken ct);
}

/// <summary>Stands in until a real client is registered: AI isn't set up.</summary>
public sealed class NoAiClient : IAiClient
{
    public bool Configured => false;
    public Task<AiReply> AskAsync(AiAsk ask, CancellationToken ct) => throw new AiUnavailableException("AI isn't set up on this server.");
}
