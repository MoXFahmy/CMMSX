using System.Collections.Concurrent;
using FourC.Cmms.Api.Features.Ai;

namespace FourC.Cmms.Tests;

/// <summary>
/// Test double for Claude: records every question; <see cref="Responder"/> (or <see cref="TokenResponder"/>, which also gets the call's token)
/// decides the answer (tests never call Claude). Setting either replaces the other.
/// </summary>
public sealed class FakeAiClient : IAiClient
{
    private Func<AiAsk, CancellationToken, Task<AiReply>> _respond = (ask, _) => Default(ask);

    public bool Configured { get; set; } = true;

    /// <summary>Decides the answer from the question alone.</summary>
    public Func<AiAsk, Task<AiReply>> Responder
    {
        get => ask => _respond(ask, CancellationToken.None);
        set => _respond = (ask, _) => value(ask);
    }

    /// <summary>0.39.0: decides the answer with the call's token, so a test can wait until the service's time limit gives up on Claude.</summary>
    public Func<AiAsk, CancellationToken, Task<AiReply>> TokenResponder
    {
        get => _respond;
        set => _respond = value;
    }

    public ConcurrentQueue<AiAsk> Asked { get; } = new();
    public List<AiAsk> Asks => Asked.ToList();

    public static Task<AiReply> Default(AiAsk ask) => Task.FromResult(Answer("{}"));

    /// <summary>An answered reply with some token use.</summary>
    public static AiReply Answer(string json) => new(false, json, "claude-opus-5-5", 1200, 300, 0, 0);

    public void Reset() { Responder = Default; Asked.Clear(); Configured = true; }

    public Task<AiReply> AskAsync(AiAsk ask, CancellationToken ct)
    {
        Asked.Enqueue(ask);
        return _respond(ask, ct);
    }
}
