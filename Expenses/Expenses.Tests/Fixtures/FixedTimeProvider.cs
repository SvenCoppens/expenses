namespace Expenses.Tests.Fixtures;

/// <summary>A clock that always returns the same moment, for services that depend on "today".</summary>
public sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => utcNow;
}
