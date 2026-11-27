using System.Security.Claims;
using System.Text;
using Expenses.Models.DTOs;
using Expenses.Services.Json;

namespace Expenses.Endpoints;

public static class TransactionImportEndpoints
{
    public static IEndpointRouteBuilder MapTransactionImportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/transactions/import/json")
            .RequireAuthorization()
            .DisableAntiforgery();

        group.MapPost("/preview", PreviewJsonImportAsync);
        group.MapPost("/", ImportJsonAsync);

        return endpoints;
    }

    private static async Task<IResult> PreviewJsonImportAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        IJsonImportService jsonImportService,
        CancellationToken cancellationToken)
    {
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Results.Unauthorized();
        }

        var (payload, tooLarge) = await ReadBodyWithLimitAsync(request.Body, JsonImportService.MaxPayloadBytes, cancellationToken);
        if (tooLarge)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var result = await jsonImportService.PreviewImportAsync(userId, payload, cancellationToken);
        if (!result.IsSuccess || result.Value is null)
        {
            return MapFailure(result.ErrorMessage, result.ErrorCode);
        }

        return Results.Ok(result.Value);
    }

    private static async Task<IResult> ImportJsonAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        IJsonImportService jsonImportService,
        bool skipDuplicates = true,
        CancellationToken cancellationToken = default)
    {
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Results.Unauthorized();
        }

        var (payload, tooLarge) = await ReadBodyWithLimitAsync(request.Body, JsonImportService.MaxPayloadBytes, cancellationToken);
        if (tooLarge)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var previewResult = await jsonImportService.PreviewImportAsync(userId, payload, cancellationToken);
        if (!previewResult.IsSuccess || previewResult.Value is null)
        {
            return MapFailure(previewResult.ErrorMessage, previewResult.ErrorCode);
        }

        var preview = previewResult.Value;
        var selected = preview.Rows
            .Where(r => !skipDuplicates || !r.IsDuplicate)
            .Select(r => r.Transaction)
            .ToList();

        if (selected.Count == 0)
        {
            return Results.Ok(new JsonImportResult(0, preview.Rows.Count, 0));
        }

        var confirmResult = await jsonImportService.ConfirmImportAsync(
            userId,
            selected,
            preview.Rows.Count,
            cancellationToken);

        if (!confirmResult.IsSuccess || confirmResult.Value is null)
        {
            return MapFailure(confirmResult.ErrorMessage, confirmResult.ErrorCode);
        }

        return Results.Ok(confirmResult.Value);
    }

    private static async Task<(string Payload, bool TooLarge)> ReadBodyWithLimitAsync(
        Stream body,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        using var memoryStream = new MemoryStream();
        var buffer = new byte[8192];
        var totalRead = 0;

        while (true)
        {
            var read = await body.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > maxBytes)
            {
                return (string.Empty, true);
            }

            memoryStream.Write(buffer, 0, read);
        }

        return (Encoding.UTF8.GetString(memoryStream.ToArray()), false);
    }

    private static IResult MapFailure(string? errorMessage, string? errorCode)
    {
        if (errorCode == "PAYLOAD_TOO_LARGE")
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        if (errorCode == "DATABASE_ERROR")
        {
            return Results.Problem(errorMessage ?? "A database error occurred.", statusCode: StatusCodes.Status500InternalServerError);
        }

        return Results.BadRequest(new { error = errorMessage ?? "Invalid request.", code = errorCode });
    }
}
