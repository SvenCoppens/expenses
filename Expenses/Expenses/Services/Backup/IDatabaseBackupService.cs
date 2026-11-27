using Expenses.Common;

namespace Expenses.Services.Backup;

public sealed record DatabaseSnapshotResult(
    byte[] Content,
    string FileName,
    long SizeBytes
);

public interface IDatabaseBackupService
{
    Task<Result<DatabaseSnapshotResult>> CreateSnapshotAsync(CancellationToken cancellationToken = default);

    Task<Result> RestoreSnapshotAsync(Stream snapshotStream, CancellationToken cancellationToken = default);
}
