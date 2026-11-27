using System.Text;
using Expenses.Data;
using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Backup;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Expenses.Tests.Services;

public sealed class DatabaseBackupServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly DatabaseBackupService _sut;

    public DatabaseBackupServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"expenses-backup-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test-app.db");
        _sut = new DatabaseBackupService(_dbPath, NullLogger<DatabaseBackupService>.Instance);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private DbContextOptions<ApplicationDbContext> CreateOptions(string dbPath) =>
        new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite($"DataSource={dbPath};Pooling=False")
            .Options;

    [Fact]
    public async Task CreateSnapshotAndRestore_RoundTripsDatabaseState()
    {
        // Arrange: create schema and seed initial data
        await using (var ctx = new ApplicationDbContext(CreateOptions(_dbPath)))
        {
            await ctx.Database.EnsureCreatedAsync();
            ctx.Users.Add(new ApplicationUser { Id = "u1", UserName = "u1@test.com", Email = "u1@test.com" });
            ctx.Transactions.Add(new Transaction
            {
                UserId = "u1",
                Date = new DateOnly(2026, 11, 1),
                Amount = 123.45m,
                Description = "Original Snapshot Tx",
                Type = TransactionType.Expense
            });
            await ctx.SaveChangesAsync();
        }

        // Act 1: create snapshot
        var snapshotResult = await _sut.CreateSnapshotAsync();
        snapshotResult.IsSuccess.Should().BeTrue();
        snapshotResult.Value!.SizeBytes.Should().BeGreaterThan(100);
        snapshotResult.Value.FileName.Should().EndWith(".db");

        // Mutate database after snapshot
        await using (var ctx = new ApplicationDbContext(CreateOptions(_dbPath)))
        {
            ctx.Transactions.Add(new Transaction
            {
                UserId = "u1",
                Date = new DateOnly(2026, 11, 20),
                Amount = 999m,
                Description = "After Snapshot Tx",
                Type = TransactionType.Expense
            });
            await ctx.SaveChangesAsync();
        }

        // Act 2: restore snapshot
        await using var restoreStream = new MemoryStream(snapshotResult.Value.Content);
        var restoreResult = await _sut.RestoreSnapshotAsync(restoreStream);

        // Assert
        restoreResult.IsSuccess.Should().BeTrue();

        await using (var ctx = new ApplicationDbContext(CreateOptions(_dbPath)))
        {
            var descriptions = await ctx.Transactions.Select(t => t.Description).ToListAsync();
            descriptions.Should().ContainSingle().Which.Should().Be("Original Snapshot Tx");
        }
    }

    [Fact]
    public async Task RestoreSnapshotAsync_NonSqliteBytes_ReturnsInvalidSqliteFileError()
    {
        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes(new string('A', 256)));

        var result = await _sut.RestoreSnapshotAsync(ms);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_SQLITE_FILE");
    }

    [Fact]
    public async Task RestoreSnapshotAsync_SqliteDbMissingRequiredTables_ReturnsInvalidSchemaError()
    {
        var invalidSchemaDb = Path.Combine(_tempDir, "other.db");
        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = invalidSchemaDb,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        await using (var conn = new SqliteConnection(connStr))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE SomeOtherTable (Id INTEGER PRIMARY KEY);";
            await cmd.ExecuteNonQueryAsync();
        }

        var bytes = await File.ReadAllBytesAsync(invalidSchemaDb);
        await using var ms = new MemoryStream(bytes);

        var result = await _sut.RestoreSnapshotAsync(ms);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("INVALID_SCHEMA");
    }
}
