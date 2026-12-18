using System.Globalization;
using System.Security.Claims;
using Expenses.Models.DTOs;
using Expenses.Services.Backup;
using Expenses.Services.Categories;
using Expenses.Services.Csv;

namespace Expenses.Endpoints;

public static class DataBackupEndpoints
{
    public static IEndpointRouteBuilder MapDataBackupEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/data")
            .RequireAuthorization();

        group.MapGet("/export/csv", ExportCsvAsync);
        group.MapGet("/export/categories", ExportCategoriesAsync);
        group.MapGet("/backup/snapshot", DownloadSnapshotAsync)
            .RequireAuthorization("AdminOnly");

        return endpoints;
    }

    private static async Task<IResult> ExportCsvAsync(
        ClaimsPrincipal user,
        ICsvExportService csvExportService,
        string? startDate = null,
        string? endDate = null,
        CancellationToken cancellationToken = default)
    {
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Results.Unauthorized();
        }

        DateOnly? parsedStart = null;
        if (!string.IsNullOrWhiteSpace(startDate))
        {
            if (!DateOnly.TryParseExact(startDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var s))
            {
                return Results.BadRequest(new { error = "Invalid startDate format. Expected yyyy-MM-dd." });
            }
            parsedStart = s;
        }

        DateOnly? parsedEnd = null;
        if (!string.IsNullOrWhiteSpace(endDate))
        {
            if (!DateOnly.TryParseExact(endDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var e))
            {
                return Results.BadRequest(new { error = "Invalid endDate format. Expected yyyy-MM-dd." });
            }
            parsedEnd = e;
        }

        if (parsedStart.HasValue && parsedEnd.HasValue && parsedStart.Value > parsedEnd.Value)
        {
            return Results.BadRequest(new { error = "startDate must be on or before endDate." });
        }

        var filter = (parsedStart.HasValue || parsedEnd.HasValue)
            ? new TransactionFilter(StartDate: parsedStart, EndDate: parsedEnd)
            : null;

        var result = await csvExportService.ExportTransactionsAsync(userId, filter, cancellationToken);
        if (!result.IsSuccess || result.Value is null)
        {
            return Results.Problem(result.ErrorMessage ?? "Failed to export CSV.", statusCode: StatusCodes.Status500InternalServerError);
        }

        return Results.File(result.Value.Content, "text/csv; charset=utf-8", result.Value.FileName);
    }

    private static async Task<IResult> ExportCategoriesAsync(
        ClaimsPrincipal user,
        ICategoryTransferService categoryTransferService,
        CancellationToken cancellationToken = default)
    {
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Results.Unauthorized();
        }

        var result = await categoryTransferService.ExportAsync(userId, cancellationToken);
        if (!result.IsSuccess || result.Value is null)
        {
            return Results.Problem(result.ErrorMessage ?? "Failed to export categories.", statusCode: StatusCodes.Status500InternalServerError);
        }

        return Results.File(result.Value.Content, "application/json", result.Value.FileName);
    }

    private static async Task<IResult> DownloadSnapshotAsync(
        IDatabaseBackupService backupService,
        CancellationToken cancellationToken = default)
    {
        var result = await backupService.CreateSnapshotAsync(cancellationToken);
        if (!result.IsSuccess || result.Value is null)
        {
            return Results.Problem(result.ErrorMessage ?? "Failed to create database snapshot.", statusCode: StatusCodes.Status500InternalServerError);
        }

        return Results.File(result.Value.Content, "application/x-sqlite3", result.Value.FileName);
    }
}
