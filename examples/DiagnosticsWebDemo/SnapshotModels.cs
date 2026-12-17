using System.Text.Json.Serialization;

internal sealed record SnapshotResponse(
    long TotalRequests,
    long TotalHits,
    long TotalCreated,
    long TotalCreateFailed,
    long TotalCancelled,
    long TotalCancelledWhileQueued,
    long TotalDestroyedByCancellation,
    long TotalExhausted,
    long TotalQueued,
    long TotalReleased,
    long ActiveConnections,
    long IdleConnections,
    int MinPoolSize,
    int MaxPoolSize,
    double HitRate,
    double QueueRate,
    double PoolUsageRate,
    double PoolCapacityRate,
    double CreateFailureRate,
    long ExportedSpans,
    [property: JsonPropertyName("spans")] List<SpanRecord> Spans,
    long SqlOk,
    long SqlFail,
    long ErrorCount,
    double AvgSqlDurationMs,
    double AvgAcquireMs,
    int LeakCount,
    [property: JsonPropertyName("leaks")] List<LeakResponse> Leaks);

internal sealed record LeakResponse(
    string Level,
    string ProviderName,
    Guid ConnectionId,
    double HeldSeconds,
    string StackFrame);
