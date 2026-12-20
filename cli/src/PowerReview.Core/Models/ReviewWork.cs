using System.Text.Json;

namespace PowerReview.Core.Models;

// Keys and results are consumer-defined. No reviewer roster, completion
// criteria, workflow order or delivery policy is implied by a receipt.
public sealed record WorkIdentity(string Resource, string Scope, string Revision, string Key, string? EventKey = null);
public sealed record WorkAttempt(int Attempt, string Owner, string Action, DateTimeOffset At, DateTimeOffset? Until);
public sealed record WorkReceipt(WorkIdentity Identity, int Attempt, string Owner, DateTimeOffset CompletedAt, JsonElement? Result);
public sealed record WorkStatus(WorkIdentity Identity, string State, int Attempt, string? Owner = null,
    DateTimeOffset? Until = null, string? LeaseId = null, WorkReceipt? Receipt = null);
