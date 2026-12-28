using Microsoft.AspNetCore.Http;

namespace Nabard.Shared;

/// <summary>Stops the work, rolls its transaction back, and tells the caller why.</summary>
public sealed class Refused(int status, string code, string message) : Exception(message)
{
    public static Refused Bad(string message) => new(StatusCodes.Status400BadRequest, "INVALID", message);
    public static Refused Missing(string message) => new(StatusCodes.Status404NotFound, "NOT_FOUND", message);

    /// <summary>Turns a refusal anywhere below into the usual error shape.</summary>
    public static async ValueTask<object?> Filter(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        try { return await next(ctx); }
        catch (Refused r) { return r.Answer(); }
    }

    private IResult Answer() => Results.Json(new ApiErrorResponse(new ApiError(code, Message)), statusCode: status);
}
