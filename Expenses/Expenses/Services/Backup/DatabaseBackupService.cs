using System.Text;
using Expenses.Common;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Expenses.Services.Backup;

public class DatabaseBackupService : IDatabaseBackupService
{
    public const long MaxSnapshotBytes = 50L * 1024L * 1024L; // 50 MB
    private static readonly byte[] SqliteMagicHeader = Encoding.ASCII.GetBytes("SQLite format 3\0");
    private static readonly string[] RequiredTables = ["AspNetUsers", "Categories", "Transactions"];

    private readonly string _databasePath;
    private readonly ILogger<DatabaseBackupService> _logger;

    public DatabaseBackupService(
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger<DatabaseBackupService> logger)
    {
        _logger = logger;
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(builder.DataSource))
        {
            throw new InvalidOperationException("SQLite DataSource is missing in 'DefaultConnection'.");
        }

        _databasePath = Path.IsPathRooted(builder.DataSource)
            ? builder.DataSource
            : Path.GetFullPath(Path.Combine(environment.ContentRootPath, builder.DataSource));
    }

    internal DatabaseBackupService(string databasePath, ILogger<DatabaseBackupService> logger)
    {
        _databasePath = databasePath;
        _logger = logger;
    }

    public async Task<Result<DatabaseSnapshotResult>> CreateSnapshotAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_databasePath))
        {
            return Result<DatabaseSnapshotResult>.Failure("Database file does not exist.", "DATABASE_NOT_FOUND");
        }

        var tempFile = Path.Combine(Path.GetTempPath(), $"expenses-snapshot-{Guid.NewGuid():N}.db");

        try
        {
            var sourceConnStr = new SqliteConnectionStringBuilder
            {
                DataSource = _databasePath,
                Mode = SqliteOpenMode.ReadOnly
            }.ToString();

            var destConnStr = new SqliteConnectionStringBuilder
            {
                DataSource = tempFile,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString();

            await using (var source = new SqliteConnection(sourceConnStr))
            await using (var destination = new SqliteConnection(destConnStr))
            {
                await source.OpenAsync(cancellationToken);
                await destination.OpenAsync(cancellationToken);
                source.BackupDatabase(destination);
            }

            var bytes = await File.ReadAllBytesAsync(tempFile, cancellationToken);
            var fileName = $"expenses-backup-{DateTime.UtcNow:yyyyMMdd-HHmmss}.db";

            return Result<DatabaseSnapshotResult>.Success(new DatabaseSnapshotResult(
                Content: bytes,
                FileName: fileName,
                SizeBytes: bytes.LongLength));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create SQLite database snapshot.");
            return Result<DatabaseSnapshotResult>.Failure("Failed to create database snapshot.", "BACKUP_ERROR");
        }
        finally
        {
            TryDeleteFile(tempFile);
        }
    }

    public async Task<Result> RestoreSnapshotAsync(Stream snapshotStream, CancellationToken cancellationToken = default)
    {
        if (snapshotStream is null)
        {
            return Result.Failure("Snapshot stream cannot be null.", "INVALID_FILE");
        }

        var tempFile = Path.Combine(Path.GetTempPath(), $"expenses-restore-{Guid.NewGuid():N}.db");

        try
        {
            long totalBytes = 0;
            await using (var fs = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await snapshotStream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    totalBytes += read;
                    if (totalBytes > MaxSnapshotBytes)
                    {
                        return Result.Failure("Snapshot file exceeds the 50 MB limit.", "FILE_TOO_LARGE");
                    }

                    await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }

            if (totalBytes < 100)
            {
                return Result.Failure("The uploaded file is not a valid SQLite database.", "INVALID_SQLITE_FILE");
            }

            // Validate SQLite magic header
            var header = new byte[SqliteMagicHeader.Length];
            await using (var checkFs = new FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var bytesRead = await checkFs.ReadAsync(header, cancellationToken);
                if (bytesRead < SqliteMagicHeader.Length || !header.AsSpan().SequenceEqual(SqliteMagicHeader))
                {
                    return Result.Failure("The uploaded file does not have a valid SQLite header.", "INVALID_SQLITE_FILE");
                }
            }

            var uploadedConnStr = new SqliteConnectionStringBuilder
            {
                DataSource = tempFile,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString();

            await using (var uploadedConn = new SqliteConnection(uploadedConnStr))
            {
                await uploadedConn.OpenAsync(cancellationToken);

                // Integrity check
                await using (var integrityCmd = uploadedConn.CreateCommand())
                {
                    integrityCmd.CommandText = "PRAGMA integrity_check;";
                    var integrityResult = (await integrityCmd.ExecuteScalarAsync(cancellationToken))?.ToString();
                    if (!string.Equals(integrityResult, "ok", StringComparison.OrdinalIgnoreCase))
                    {
                        return Result.Failure("The uploaded SQLite database failed integrity verification.", "CORRUPT_DATABASE");
                    }
                }

                // Required schema tables check
                await using var tablesCmd = uploadedConn.CreateCommand();
                tablesCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table';";
                HashSet<string> existingTables = new(StringComparer.OrdinalIgnoreCase);
                await using (var reader = await tablesCmd.ExecuteReaderAsync(cancellationToken))
                {
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        existingTables.Add(reader.GetString(0));
                    }
                }

                foreach (var required in RequiredTables)
                {
                    if (!existingTables.Contains(required))
                    {
                        return Result.Failure(
                            $"The uploaded database is missing the required '{required}' table.",
                            "INVALID_SCHEMA");
                    }
                }

                // Ensure target directory exists
                var targetDir = Path.GetDirectoryName(_databasePath);
                if (!string.IsNullOrEmpty(targetDir))
                {
                    Directory.CreateDirectory(targetDir);
                }

                SqliteConnection.ClearAllPools();

                var targetConnStr = new SqliteConnectionStringBuilder
                {
                    DataSource = _databasePath,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Pooling = false
                }.ToString();

                await using var targetConn = new SqliteConnection(targetConnStr);
                await targetConn.OpenAsync(cancellationToken);
                uploadedConn.BackupDatabase(targetConn);
            }

            SqliteConnection.ClearAllPools();
            _logger.LogInformation("SQLite database snapshot restored successfully to {DatabasePath}.", _databasePath);
            return Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SqliteException ex)
        {
            _logger.LogWarning(ex, "Invalid SQLite file uploaded during restore.");
            return Result.Failure("The uploaded file could not be opened as a valid SQLite database.", "INVALID_SQLITE_FILE");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while restoring SQLite database snapshot.");
            return Result.Failure("An error occurred while restoring the database snapshot.", "RESTORE_ERROR");
        }
        finally
        {
            TryDeleteFile(tempFile);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }
}
