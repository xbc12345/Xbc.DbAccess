using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Xbc.DbAccess;
using Xbc.DbAccess.Diagnostics;
using Xbc.DbAccess.Sqlite;

// ============================================================================
// Diagnostics Web 接入示例：ASP.NET Core 网站内接入 Xbc.DbAccess 可观测性诊断，
// 覆盖可观测三件套（结构化日志 / 指标 / 链路追踪）+ 连接池完整统计 + 异常场景制造。
//
// 运行：dotnet run（http://localhost:5080），浏览器打开首页即仪表盘；
//       首页含调用链路瀑布（内置零依赖渲染）；三件套均经 OTLP 导出到 localhost:4317 供外部后端消费。
// ============================================================================

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:5080");

// 1. 结构化日志（可观测三件套之一）：容器日志经 OTel 日志管道 OTLP 导出到 Aspire Dashboard；
//    库内日志（慢查询告警、泄漏告警等）稍后经 DbAccessDiagnosticLog.Configure 接入容器一起导出
builder.Logging.AddOpenTelemetry(logging =>
{
    logging.IncludeScopes = true;
    logging.ParseStateValues = true;
    logging.AddOtlpExporter(o => o.Endpoint = new Uri("http://localhost:4317"));
});

// 2. OTel Traces / Metrics：订阅库内 ActivitySource 与 Meter
//    InMemorySpanCollector 滚动收集最近 Span（UI 渲染调用链瀑布）；OTLP 导出供外部后端（Dashboard/Jaeger/Tempo）消费
//    注意1：provider 与 ActivitySource 必须静态长期持有，否则 GC 回收后 listener 断开、StartActivity 静默返回 null
//    注意2：OpenTelemetry 1.9 + WebApplicationBuilder 组合下，宿主启动过程中 SDK listener 会被移除（实测 Run 前
//           注册则启动后 StartActivity 返回 null），因此 provider 在 ApplicationStarted 后注册；UI 瀑布不依赖
//           SDK 管道——手动 ActivityListener（ActivityStopped 回调喂 collector，行为已实测稳定）负责采集
var spanCollector = new InMemorySpanCollector();

var app = builder.Build();

// 宿主启动完成后注册遥测 provider 与手动采集 listener（listener 注册成功的前置条件，见上方注意 2）
app.Lifetime.ApplicationStarted.Register(() =>
{
    // 源名用常量匹配：ShouldListenTo 若引用 Telemetry.Web.Name，ActivitySource 构建期通知 listener 时
    // 静态字段尚未初始化完成会自引用抛 NRE
    const string WebSourceName = "DiagnosticsWebDemo";

    ActivitySource.AddActivityListener(new ActivityListener
    {
        ShouldListenTo = s => s.Name == DbAccessActivitySource.Name || s.Name == WebSourceName,
        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        ActivityStopped = spanCollector.Add
    });

    Telemetry.Tracer = Sdk.CreateTracerProviderBuilder()
        .SetResourceBuilder(ResourceBuilder.CreateDefault()
            .AddService("DiagnosticsWebDemo"))
        .AddSource(DbAccessActivitySource.Name)
        .AddSource(Telemetry.Web.Name)
        .AddOtlpExporter(o => o.Endpoint = new Uri("http://localhost:4317"))
        .Build();

    Telemetry.Meter = Sdk.CreateMeterProviderBuilder()
        .AddMeter(DbAccessMetrics.MeterName)
        .AddOtlpExporter(o => o.Endpoint = new Uri("http://localhost:4317"))
        .Build();
});

// 1b. 库内诊断日志接入容器日志（随容器日志一起走 OTLP 结构化导出）
DbAccessDiagnosticLog.Configure(app.Services.GetRequiredService<ILoggerFactory>());

// 3. 慢查询告警阈值（演示调低；生产环境按需配置）
DbAccessDiagnosticLog.SlowQueryThreshold = TimeSpan.FromMilliseconds(200);

// 4. MeterListener 本地聚合：把库内 OTel 指标聚合成快照供 UI 展示
//    （仅订阅 Xbc.DbAccess 的耗时/次数 instrument，按 error.type 维度分别累计）
var metricTotals = new ConcurrentDictionary<string, (double Sum, long Count)>();

var meterListener = new MeterListener
{
    InstrumentPublished = (instrument, listener) =>
    {
        if (instrument.Meter.Name == DbAccessMetrics.MeterName
            && (instrument.Name == DbAccessMetrics.SqlDurationMetricName
                || instrument.Name == DbAccessMetrics.SqlCountMetricName
                || instrument.Name == DbAccessMetrics.ConnectionAcquireMetricName))
        {
            listener.EnableMeasurementEvents(instrument);
        }
    }
};

void Accumulate(string instrumentName, double measurement, string errorType)
{
    metricTotals.AddOrUpdate(
        $"{instrumentName}|{errorType}",
        _ => (measurement, 1),
        (_, existing) => (existing.Sum + measurement, existing.Count + 1));
}

string? FindErrorType(ReadOnlySpan<KeyValuePair<string, object?>> tags)
{
    foreach (var tag in tags)
    {
        if (tag.Key == "error.type")
        {
            return tag.Value?.ToString();
        }
    }
    return null;
}

meterListener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) =>
    Accumulate(instrument.Name, measurement, FindErrorType(tags) ?? string.Empty));
meterListener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
    Accumulate(instrument.Name, measurement, FindErrorType(tags) ?? string.Empty));
meterListener.Start();

// 演示用池容量常量：制造池满/耗尽场景的占池数量与工厂 MaxPoolSize 必须一致
const int DemoMaxPoolSize = 2;

// 创建池化工厂：启用连接统计与泄漏追踪（RecordStackTrace 记录借出堆栈定位泄漏源头）
var dbFile = Path.Combine(AppContext.BaseDirectory, "diagnostics_web_demo.db");
if (File.Exists(dbFile))
{
    File.Delete(dbFile);
}

var factory = SqliteAccessFactory.CreateSqliteFactory(options =>
{
    options.ConnectionString = $"Data Source={dbFile}";
    options.EnableStatistics = true;
    options.ConnectionTrackingOptions = new DbConnectionTrackingOptions
    {
        Enabled = true,
        RecordStackTrace = true
    };

    // 启用内建进程内连接池；MaxPoolSize=2、等待超时 500ms 便于制造池满/耗尽场景（生产按负载配置）
    options.PoolOptions = new DbConnectionPoolOptions
    {
        Enabled = true,
        MinPoolSize = 1,
        MaxPoolSize = DemoMaxPoolSize,
        ConnectionWaitTimeout = TimeSpan.FromMilliseconds(500)
    };

    options.ConnectionTrackingOptions.PossibleLeakHoldTimeThreshold = TimeSpan.FromSeconds(3);
    options.ConnectionTrackingOptions.CriticalLeakHoldTimeThreshold = TimeSpan.FromSeconds(6);
});

// 建表 + 种子数据：走独立工厂（不启用统计与池化），启动期的 7 次 SQL 借出不计入主工厂池统计，仪表盘从 0 开始
var seedFactory = SqliteAccessFactory.CreateSqliteFactory(options => options.ConnectionString = $"Data Source={dbFile}");
using (var db = seedFactory.Create())
{
    await db.ExecuteNonQueryAsync("CREATE TABLE IF NOT EXISTS Users (user_id INTEGER PRIMARY KEY, user_name TEXT NOT NULL)");
    var count = await db.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM Users");
    if (count == 0)
    {
        for (var i = 1; i <= 5; i++)
        {
            await db.ExecuteNonQueryAsync($"INSERT INTO Users (user_name) VALUES ('用户{i}')");
        }
    }
}

// 借出连接的持有容器：泄漏演示与占池场景分开，避免互相干扰归还
// （IDbAccess 与 IDbConnectionScope 配对持有——IDbAccess.Dispose 负责释放连接作用域管理器，二者需一起释放）
var leakedScopes = new ConcurrentDictionary<Guid, ScopeEntry>();
var occupiedScopes = new ConcurrentDictionary<Guid, ScopeEntry>();

// 示例侧捕获的执行异常计数（库侧同时以 error.type 维度记录 SqlCount）
var errorCount = 0L;

// 借满连接池，为池等待取消/耗尽场景做准备
// （名额计算须包含泄漏演示容器已占用的连接，否则池已被泄漏占满时循环借出会反复抛池耗尽）
async Task<int> FillPoolAsync()
{
    try
    {
        while (occupiedScopes.Count + leakedScopes.Count < DemoMaxPoolSize)
        {
            var db = factory.Create();
            var scope = await db.BeginConnectionScopeAsync();
            occupiedScopes[scope.ScopeId] = new ScopeEntry(db, scope);
        }
    }
    catch
    {
        ReleaseAll(occupiedScopes);
        throw;
    }
    return occupiedScopes.Count;
}

// 释放容器内全部借出连接（先归还作用域，再释放 IDbAccess 的作用域管理器上下文）
int ReleaseAll(ConcurrentDictionary<Guid, ScopeEntry> container)
{
    foreach (var entry in container.Values)
    {
        entry.Scope.Dispose();
        entry.Db.Dispose();
    }
    var released = container.Count;
    container.Clear();
    return released;
}

// 泄漏堆栈展示：库侧 GetStackTrace 已过滤库内帧，此处取第一个带源文件信息的业务帧——
// async 基础设施帧（AsyncTaskMethodBuilder.Start 等）穿插在异步调用链中且无文件信息，
// 格式固定为 "<filename unknown>:0:0"，按此占位符跳过；未开启堆栈记录时 AcquireStackTrace
// 为 null（其他工厂也可能注册进泄漏快照），返回空串防 NRE
static string FirstBorrowerFrame(string stackTrace)
{
    return string.IsNullOrEmpty(stackTrace)
        ? ""
        : stackTrace.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Length > 0 && !line.Contains("<filename unknown>")) ?? "";
}

// 6. 诊断快照接口：池化统计（含取消/创建失败）+ OTel 指标聚合 + 泄漏快照
//    （无状态查询，也可由 HostedService 定时巡检接入告警）
app.MapGet("/api/snapshot", () =>
{
    var stats = factory.ConnectionManager.GetStatistics();
    var leaks = DbAccessConnectionDiagnostics.GetLeakedConnections();

    // 池耗尽计数在内建池具体统计类上（接口未暴露）；池化下补充命中率/空闲数/借出中数
    var pooledStats = stats as PoolingDbConnectionStatistics;
    var exhausted = pooledStats?.TotalExhausted ?? 0;
    var active = pooledStats?.ActiveConnections ?? stats.AliveConnections;
    var idle = pooledStats?.IdleConnections ?? 0;
    var hitRate = Math.Round(pooledStats?.HitRate ?? 0, 1);
    var queueRate = Math.Round(pooledStats?.QueueRate ?? 0, 1);
    var poolUsage = Math.Round(pooledStats?.PoolUsageRate ?? 0, 1);
    var poolCapacity = Math.Round(pooledStats?.PoolCapacityRate ?? 0, 1);
    var createFailureRate = Math.Round(pooledStats?.CreateFailureRate ?? 0, 1);

    // SqlCount 按 error.type 维度分别累计（失败记录的是异常类型 FullName，不依赖具体类型名）
    long sqlOk = 0, sqlFail = 0;
    foreach (var (key, value) in metricTotals)
    {
        if (!key.StartsWith($"{DbAccessMetrics.SqlCountMetricName}|"))
            continue;
        if (key.EndsWith("|"))
            sqlOk += value.Count;
        else
            sqlFail += value.Count;
    }
    var duration = metricTotals.GetOrAdd($"{DbAccessMetrics.SqlDurationMetricName}|", (0, 0));
    var acquire = metricTotals.GetOrAdd($"{DbAccessMetrics.ConnectionAcquireMetricName}|", (0, 0));

    return Results.Ok(new SnapshotResponse(
        stats.TotalRequests,
        pooledStats?.TotalHits ?? 0,
        stats.TotalCreated,
        stats.TotalCreateFailed,
        stats.TotalCancelled,
        pooledStats?.TotalCancelledWhileQueued ?? 0,
        pooledStats?.TotalDestroyedByCancellation ?? 0,
        exhausted,
        pooledStats?.TotalQueued ?? 0,
        pooledStats?.TotalReleased ?? 0,
        active,
        idle,
        pooledStats?.MinPoolSize ?? 0,
        pooledStats?.MaxPoolSize ?? 0,
        hitRate,
        queueRate,
        poolUsage,
        poolCapacity,
        createFailureRate,
        spanCollector.ExportedCount,
        spanCollector.RecentSpans(),
        sqlOk,
        sqlFail,
        errorCount,
        duration.Count == 0 ? 0 : Math.Round(duration.Sum / duration.Count * 1000, 2),
        acquire.Count == 0 ? 0 : Math.Round(acquire.Sum / acquire.Count * 1000, 2),
        leaks.Count,
        leaks.Select(leak => new LeakResponse(
            leak.IsCritical ? "严重" : "可能",
            leak.ProviderName,
            leak.TrackingInfo.ConnectionId,
            Math.Round(leak.TrackingInfo.CurrentHoldDuration.TotalSeconds, 1),
            FirstBorrowerFrame(leak.TrackingInfo.AcquireStackTrace))).ToList()));
});

app.MapPost("/api/query", async () =>
{
    using var activity = Telemetry.Web.StartActivity("api/query");
    using var db = factory.Create();
    var total = await db.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM Users");
    return Results.Ok(new { total, traceId = activity?.TraceId.ToString() });
});

app.MapPost("/api/slow", async () =>
{
    // 递归 CTE 压合延迟模拟慢查询：超过 200ms 阈值触发慢查询告警（结构化日志走 OTLP → Dashboard Logs）
    // 链路形态：api/slow（Web 层）→ Xbc.DbAccess.Execute（库层，带 db.query.text），Dashboard Traces 页可看瀑布
    using var activity = Telemetry.Web.StartActivity("api/slow");
    using var db = factory.Create();
    var sw = Stopwatch.StartNew();
    await db.ExecuteScalarAsync<long>(@"
            WITH RECURSIVE cnt(x) AS
            (
                SELECT 1
                UNION ALL
                SELECT x + 1 FROM cnt WHERE x < 3000000
            )
            SELECT COUNT(*) FROM cnt");
    activity?.SetTag("demo.elapsed_ms", sw.ElapsedMilliseconds);
    return Results.Ok(new { elapsedMs = sw.ElapsedMilliseconds, traceId = activity?.TraceId.ToString() });
});

app.MapPost("/api/error", async () =>
{
    // 制造异常数据：非法 SQL 触发执行异常——库侧 SqlCount 以 error.type 维度记录、Span 标 Error
    using var activity = Telemetry.Web.StartActivity("api/error");
    using var db = factory.Create();
    try
    {
        await db.ExecuteNonQueryAsync("SELECT * FROM NoSuchTable");
        return Results.Ok(new { error = false, traceId = activity?.TraceId.ToString() });
    }
    catch (Exception ex)
    {
        Interlocked.Increment(ref errorCount);
        activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
        return Results.Ok(new { error = true, traceId = activity?.TraceId.ToString() });
    }
});

app.MapPost("/api/cancel", async () =>
{
    // 制造取消数据：借满池（MaxPoolSize=2）后再次借出，等待池名额时 200ms 后取消
    // ——池化统计 TotalCancelled +1，并分解到 TotalCancelledWhileQueued（排队取消，无销毁成本）
    using var activity = Telemetry.Web.StartActivity("api/cancel");
    var filled = await FillPoolAsync();
    using var db = factory.Create();
    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
    try
    {
        await db.BeginConnectionScopeAsync(cts.Token);
        ReleaseAll(occupiedScopes);
        return Results.Ok(new { cancelled = false, traceId = activity?.TraceId.ToString() });
    }
    catch (OperationCanceledException)
    {
        activity?.SetStatus(ActivityStatusCode.Error, "等待池名额被取消");
        ReleaseAll(occupiedScopes);
        return Results.Ok(new { cancelled = true, filled, traceId = activity?.TraceId.ToString() });
    }
});

app.MapPost("/api/exhausted", async () =>
{
    // 制造池耗尽：借满池后再次借出，等待超过 ConnectionWaitTimeout（500ms）抛池耗尽异常
    // ——池化统计 TotalExhausted +1
    using var activity = Telemetry.Web.StartActivity("api/exhausted");
    var filled = await FillPoolAsync();
    using var db = factory.Create();
    try
    {
        await db.BeginConnectionScopeAsync();
        ReleaseAll(occupiedScopes);
        return Results.Ok(new { exhausted = false, traceId = activity?.TraceId.ToString() });
    }
    catch (PoolingDbConnectionExhaustedException ex)
    {
        activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
        ReleaseAll(occupiedScopes);
        return Results.Ok(new { exhausted = true, filled, traceId = activity?.TraceId.ToString() });
    }
});

app.MapPost("/api/leak", async () =>
{
    // 借出连接并持有不归还——超过阈值（3s 可能泄漏 / 6s 严重泄漏）后出现在泄漏快照中；
    // 泄漏演示上限为 MaxPoolSize 个连接（此处为 2），借满后再借会等待超时抛池耗尽
    using var activity = Telemetry.Web.StartActivity("api/leak");
    try
    {
        var db = factory.Create();
        var scope = await db.BeginConnectionScopeAsync();
        leakedScopes[scope.ScopeId] = new ScopeEntry(db, scope);
        return Results.Ok(new { scope.ScopeId, leakedCount = leakedScopes.Count, traceId = activity?.TraceId.ToString() });
    }
    catch (PoolingDbConnectionExhaustedException ex)
    {
        activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
        return Results.Ok(new { leakedCount = leakedScopes.Count, exhausted = true, traceId = activity?.TraceId.ToString() });
    }
});

app.MapPost("/api/return-leaks", () =>
{
    // 归还全部泄漏演示连接：泄漏从快照中消失（仅清泄漏容器，不影响占池场景）
    var returned = ReleaseAll(leakedScopes);
    return Results.Ok(new { returned });
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.Run();
