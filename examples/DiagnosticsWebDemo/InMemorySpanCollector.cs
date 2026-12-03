using System.Diagnostics;

/// <summary>
/// Span 内存收集器：由手动 ActivityListener 的 ActivityStopped 回调喂入（不依赖 OTel SDK 管道），
/// 滚动保留最近 200 个 Span，供 UI 按 TraceId 分组渲染调用链瀑布（零外部依赖的可视化链路）。
/// </summary>
internal sealed class InMemorySpanCollector
{
    private readonly object gate = new();
    private readonly Queue<SpanRecord> records = new();

    public long ExportedCount => Interlocked.Read(ref exportedCount);

    private long exportedCount;

    public void Add(Activity activity)
    {
        var queryText = activity.Tags.FirstOrDefault(t => t.Key == "db.query.text").Value;
        var record = new SpanRecord(
            activity.TraceId.ToString(),
            activity.SpanId.ToString(),
            activity.ParentSpanId.ToString(),
            activity.DisplayName,
            activity.StartTimeUtc.Ticks,
            activity.Duration.TotalMilliseconds,
            activity.Status == ActivityStatusCode.Error,
            queryText is null || queryText.Length <= 90 ? queryText ?? "" : queryText[..90] + "…");

        lock (gate)
        {
            Interlocked.Increment(ref exportedCount);
            records.Enqueue(record);
            while (records.Count > 200)
            {
                records.Dequeue();
            }
        }
    }

    public List<SpanRecord> RecentSpans()
    {
        lock (gate)
        {
            return records.ToList();
        }
    }
}

internal sealed record SpanRecord(
    string TraceId,
    string SpanId,
    string ParentSpanId,
    string Name,
    long StartTicks,
    double DurationMs,
    bool IsError,
    string QueryText);
