using System.Text.Json;
using System.Text.Json.Serialization;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Pm;

namespace FourC.Cmms.Api.Features.Fmea;

// The types the AI draft (0.39.0) and the manual reading share: what a reader works with, what it answers, and how its items are stored.

/// <summary>One failure mode an AI draft proposes (already checked): its ratings, why, the cause codes it links and its tasks. <c>AlreadyInFmea</c>: the category has a mode of that name.</summary>
internal sealed record FmeaModeDraft(string Name, string? Effect, string? Causes, string? Controls, int Severity, int Occurrence, int Detection, string? RatingReason,
    List<Guid> FailureCodeIds, List<FmeaTaskDraft> Tasks, bool AlreadyInFmea);

/// <summary>One task of a proposed failure mode; the steps are shaped as a task's own steps are (no Arabic yet).</summary>
internal sealed record FmeaTaskDraft(string Description, FmeaStrategy Strategy, int? Frequency, FrequencyUnit? Unit, decimal? EstimatedHours, List<FmeaStep> Steps);

/// <summary>One work template a manual reading proposes, with where in the manual it was found (<c>Page</c> and <c>Quote</c> are as the answer gave them, checked later).</summary>
internal sealed record ManualTemplateDraft(string Name, int? Frequency, FrequencyUnit? Unit, string? Trade, decimal? EstimatedHours, int? Page, string? Quote, List<ManualStepDraft> Steps);

internal sealed record ManualStepDraft(string Text, StepType Type, string? Unit, int? Page);

/// <summary>What a reader (a draft or a manual reading) works with: the organization's database, the AI service (as the person who pressed) and the file store.</summary>
internal sealed record FmeaReadContext(CmmsDbContext Db, AiService Ai, IFileStorage Files);

/// <summary>A reader's result: the items in answer order (all Open), the manual's page count when known, the AI call's log row and the checked answer.</summary>
internal sealed record FmeaReadResult(List<FmeaProposalItem> Items, int? PageCount, Guid AiCallId, string AnswerJson);

/// <summary>A reader's clean failure: <see cref="Key"/> is an <see cref="FmeaFailures"/> key the proposal is failed with.</summary>
internal sealed class FmeaFailedException(string key) : Exception(key)
{
    public string Key { get; } = key;
}

internal static class FmeaProposals
{
    /// <summary>How an item's <c>PayloadJson</c> is written and read: camelCase names, enums by name as the API writes them (PascalCase).</summary>
    internal static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
}
