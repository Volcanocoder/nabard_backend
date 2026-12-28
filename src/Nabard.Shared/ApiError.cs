namespace Nabard.Shared;

/// <summary>Every failed request returns this one shape: { "error": { code, message, details } }.</summary>
public sealed record ApiError(string Code, string Message, object? Details = null);

public sealed record ApiErrorResponse(ApiError Error);
