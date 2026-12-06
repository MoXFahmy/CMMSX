using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Api.Features.Qualifications;

/// <summary>
/// How work being made treats a person on it who lacks a qualification a permit type of the job needs (0.41.0). <see cref="Person"/>: someone is
/// choosing the people (the web form, a request approved by hand) and is refused. <see cref="Background"/>: nobody is there to ask (PM generation,
/// group PMs, a checklist follow-up, automatic approval, the phone), so the person is left off and the creation note says so.
/// </summary>
public enum CheckMode { Person = 1, Background = 2 }

/// <summary>
/// What the check at creation told the caller: the warnings (a qualification the work's own list asks for) and, in the background, the people left
/// off. English sentences of <see cref="Core.People.QualificationRules"/> with the names and dates in the reader's language, each for
/// <see cref="Translator.T"/> on its own.
/// </summary>
public sealed record QualificationOutcome(IReadOnlyList<string> Warnings, IReadOnlyList<string> LeftOff)
{
    public static QualificationOutcome None { get; } = new([], []);
}

/// <summary>
/// Work made in person was refused: someone on it lacks a qualification a permit type of the job needs (0.41.0). <see cref="Messages"/> are the
/// block sentences in English with the names and dates already in the reader's language; each is translated once, on its own: as one field's
/// messages through <see cref="ToValidator"/>, or as <see cref="Exception.Message"/> when nothing catches it (the general handler then leaves it
/// as it is).
/// </summary>
public sealed class QualificationBlockedException(IReadOnlyList<string> messages) : DomainException(string.Join(" ", messages))
{
    public IReadOnlyList<string> Messages { get; } = messages;

    /// <summary>Each sentence in the reader's language on its own, joined with a space (a whole join translated at once would mix the two).</summary>
    public override string Message => string.Join(" ", Messages.Select(m => Translator.T(m)));

    /// <summary>The sentences as the assignees' messages; <see cref="Validator.Problem"/> translates each of them, once.</summary>
    public Validator ToValidator()
    {
        var v = new Validator();
        foreach (var m in Messages) v.Add("assigneeIds", m);
        return v;
    }
}
