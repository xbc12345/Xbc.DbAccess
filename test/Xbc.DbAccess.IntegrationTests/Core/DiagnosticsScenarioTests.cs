using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Xbc.DbAccess.Diagnostics;
using Xbc.DbAccess.Entity;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// 诊断面（ActivitySource / Metrics / 慢查询告警 / 泄漏查询）的真库回归，单元层全用 mock，真库执行路径未跑过：
    /// SQL 执行 span 的 OTel 语义约定 tag（db.system.name/db.operation.name/db.query.text）、失败 span 的 exception 事件与 error.type、
    /// 池仪表经真实池统计的观测、慢查询阈值触发的 Warn 日志路由、连接追踪开启下泄漏查询的快照可用性。
    /// </summary>
    /// <remarks>
    /// 诊断设施为全局静态（ActivitySource/Meter/SlowQueryThreshold/泄漏注册表），方言子类必须串行执行，
    /// 避免并行实例互相覆盖全局配置或串台快照（DisableParallelization 集合，同单元层 DbAccessMetricsGaugeTests 先例）。
    /// </remarks>
    [Collection("DiagnosticsScenarioSerial")]
    public abstract class DiagnosticsScenarioTestsBase : RealDbTestBase
    {
        protected DiagnosticsScenarioTestsBase(RealDbDialect dialect) : base(dialect)
        {
        }

        protected override Type[] EntityTypes => new[] { typeof(DiagProbe) };

        /// <summary>取连接池统计快照（GetStatistics 返回一次性快照对象，每次须重新取）。</summary>
        private static PoolingDbConnectionStatistics GetPoolStats(IDbAccessFactory factory)
        {
            return Assert.IsAssignableFrom<PoolingDbConnectionStatistics>(factory.ConnectionManager.GetStatistics());
        }

        /// <summary>收集特定 ActivitySource 的 span（ActivityStopped 回调收集已结束的 Activity）。</summary>
        private static ActivityListener StartSpanCollector(List<Activity> collected)
        {
            var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == DbAccessActivitySource.Name,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => collected.Add(activity)
            };
            ActivitySource.AddActivityListener(listener);
            return listener;
        }

        [SkippableFact]
        public async Task ActivitySpan_EmitsOtelTagsForRealSqlCommand()
        {
            SkipIfDialectUnavailable();
            var spans = new List<Activity>();
            using var listener = StartSpanCollector(spans);

            await DbAccess.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_diag_probe")}");

            // 真库执行路径产生 SQL 执行 span：名称/Kind/OTel 语义约定 tag。
            // listener 按本方言的探针 SQL 过滤（并行测试类的查询不产生同文本 span，串行集合内互不串扰）
            var span = Assert.Single(spans, s => (s.GetTagItem("db.query.text") as string)?.Contains(Qi("it_diag_probe")) == true);
            Assert.Equal(DbAccessActivitySource.ActivityName, span.OperationName);
            Assert.Equal(ActivityKind.Client, span.Kind);
            Assert.False(string.IsNullOrEmpty(span.GetTagItem("db.system.name") as string));
            Assert.False(string.IsNullOrEmpty(span.GetTagItem("db.operation.name") as string));
            Assert.Null(span.GetTagItem("error.type"));
        }

        [SkippableFact]
        public async Task ActivitySpan_ExceptionEvent_OnFailedExecution()
        {
            SkipIfDialectUnavailable();
            var spans = new List<Activity>();
            using var listener = StartSpanCollector(spans);

            // 执行引用不存在表的 SQL：span 记录 OTel 约定的 exception 事件与 error.type tag
            await Assert.ThrowsAnyAsync<Exception>(() =>
                DbAccess.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_diag_not_exists")}"));

            var span = Assert.Single(spans, s => (s.GetTagItem("db.query.text") as string)?.Contains(Qi("it_diag_not_exists")) == true);
            Assert.Equal(DbAccessActivitySource.ActivityName, span.OperationName);
            Assert.False(string.IsNullOrEmpty(span.GetTagItem("error.type") as string));

            var exceptionEvent = Assert.Single(span.Events, e => e.Name == "exception");
            Assert.False(string.IsNullOrEmpty(exceptionEvent.Tags.Single(t => t.Key == "exception.type").Value as string));
            Assert.False(string.IsNullOrEmpty(exceptionEvent.Tags.Single(t => t.Key == "exception.message").Value as string));
        }

        [SkippableFact]
        public async Task Metrics_PoolGauges_ObserveRealPool()
        {
            SkipIfDialectUnavailable();
            // 真池管理器注册进指标注册表后，池仪表经回调读取真实池统计：
            // MaxSize 精确反映池容量，Idle/Active 与 GetStatistics 快照一致（本测试类串行，独立 Max=2 池专属）
            using var factory = CreatePooledDbAccessFactory(minPoolSize: 0, maxPoolSize: 2, connectionWaitTimeout: TimeSpan.FromSeconds(3));

            using (var db = factory.Create())
            {
                await db.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_diag_probe")}");
            }

            var maxSizes = DbAccessMetrics.ObservePoolMaxSize().ToList();
            Assert.Contains(maxSizes, m => m.Value == 2);

            var stats = GetPoolStats(factory);
            Assert.Equal(0, stats.ActiveConnections);
            Assert.True(stats.IdleConnections >= 1);

            var idles = DbAccessMetrics.ObservePoolIdleConnections().ToList();
            Assert.Contains(idles, m => m.Value == stats.IdleConnections);

            var actives = DbAccessMetrics.ObserveActiveConnections().ToList();
            Assert.Contains(actives, m => m.Value == stats.ActiveConnections);
        }

        [SkippableFact]
        public async Task Metrics_ConnectionAcquire_RecordsRealAcquire()
        {
            SkipIfDialectUnavailable();

            // MeterListener 直接采集连接获取直方图：真库工厂的连接获取路径产生测量（provider tag 与正耗时）。
            // 本集合串行执行，listener 存活期间仅本测试产生该 instrument 测量
            var measurements = new List<(double Value, string Provider)>();
            using var listener = new MeterListener();
            listener.InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == DbAccessMetrics.MeterName && instrument.Name == DbAccessMetrics.ConnectionAcquireMetricName)
                    meterListener.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<double>((_, measurement, tags, _) =>
            {
                var provider = string.Empty;
                foreach (var tag in tags)
                {
                    if (tag.Key == "provider")
                        provider = tag.Value as string ?? string.Empty;
                }

                lock (measurements)
                    measurements.Add((measurement, provider));            });
            listener.Start();

            await DbAccess.ExecuteScalarAsync<int>("SELECT 1");

            Assert.Contains(measurements, m => !string.IsNullOrEmpty(m.Provider) && m.Value > 0);
        }

        [SkippableFact]
        public async Task SlowQueryLogging_WarnsOnRealExecution()
        {
            SkipIfDialectUnavailable();
            var warnings = new List<string>();
            var loggerFactory = new CollectingLoggerFactory(warnings);
            DbAccessDiagnosticLog.Configure(loggerFactory);
            // 阈值取零（duration >= 0 恒真）：真库本地执行耗时不稳定（可能 <1ms），保证触发路径可验证
            DbAccessDiagnosticLog.SlowQueryThreshold = TimeSpan.Zero;
            try
            {
                await DbAccess.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_diag_probe")}");
            }
            finally
            {
                // 还原全局静态配置，避免影响其他测试
                DbAccessDiagnosticLog.SlowQueryThreshold = null;
                DbAccessDiagnosticLog.Configure(null);
            }

            // 慢查询告警路由到 DbAccessDiagnosticLog 的 Warning（类别 = nameof(DbAccessMetrics)），
            // 零阈值恒触发，日志内容携带 SQL 文本
            Assert.Contains(warnings, w => w.Contains("DbAccessMetrics") && w.Contains("it_diag_probe") && w.Contains("SQL 执行耗时"));
        }

        [SkippableFact]
        public async Task LeakQuery_TrackingEnabled_ReturnsSnapshot()
        {
            SkipIfDialectUnavailable();

            // 追踪开启的池化工厂：泄漏查询在真库执行路径上可用（阈值 5/10 分钟未到，快照应为空或不含本工厂泄漏）
            using var factory = CreatePooledDbAccessFactory(minPoolSize: 0, maxPoolSize: 2, connectionWaitTimeout: TimeSpan.FromSeconds(3));
            using var db = factory.Create();

            await using (var tran = await db.BeginTransactionAsync())
            {
                await new EntitySet<DiagProbe>(db).InsertAsync(new DiagProbe { Name = "tracked" });
                // 连接借出未归还（事务占住）：泄漏快照查询不抛错（未达阈值不判泄漏）
                var leaks = DbAccessConnectionDiagnostics.GetLeakedConnections();
                Assert.NotNull(leaks);
                await tran.CommitAsync();
            }

            Assert.NotNull(DbAccessConnectionDiagnostics.GetLeakedConnections());
        }

        /// <summary>收集 Warning 及以上日志的最简工厂。</summary>
        private sealed class CollectingLoggerFactory(List<string> sink) : ILoggerFactory
        {
            public ILogger CreateLogger(string categoryName) => new CollectingLogger(sink, categoryName);

            public void AddProvider(ILoggerProvider provider)
            {
            }

            public void Dispose()
            {
            }
        }

        private sealed class CollectingLogger(List<string> sink, string categoryName) : ILogger
        {
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => null!;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            {
                if (IsEnabled(logLevel))
                    sink.Add($"{categoryName}: {formatter(state, exception)}");
            }
        }

        #region 测试实体

        /// <summary>诊断场景探针实体（本测试类专属，表名 it_diag_probe）。</summary>
        [Table("it_diag_probe")]
        public class DiagProbe
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; }
        }

        #endregion
    }

    /// <summary>诊断场景串行集合（诊断设施为全局静态，方言子类禁止并行）。</summary>
    [CollectionDefinition("DiagnosticsScenarioSerial", DisableParallelization = true)]
    public class DiagnosticsScenarioSerialCollection
    {
    }

    /// <summary>诊断场景的 PostgreSQL 真库用例。</summary>
    [Collection("DiagnosticsScenarioSerial")]
    public class PgSqlDiagnosticsScenarioTests : DiagnosticsScenarioTestsBase
    {
        public PgSqlDiagnosticsScenarioTests() : base(PgSql)
        {
        }
    }

    /// <summary>诊断场景的 SQL Server 真库用例。</summary>
    [Collection("DiagnosticsScenarioSerial")]
    public class SqlServerDiagnosticsScenarioTests : DiagnosticsScenarioTestsBase
    {
        public SqlServerDiagnosticsScenarioTests() : base(RealDbDialect.SqlServer)
        {
        }
    }

    /// <summary>诊断场景的 MySQL 真库用例。</summary>
    [Collection("DiagnosticsScenarioSerial")]
    public class MySqlDiagnosticsScenarioTests : DiagnosticsScenarioTestsBase
    {
        public MySqlDiagnosticsScenarioTests() : base(RealDbDialect.MySql)
        {
        }
    }

    /// <summary>诊断场景的 Oracle 真库用例。</summary>
    [Collection("DiagnosticsScenarioSerial")]
    public class OracleDiagnosticsScenarioTests : DiagnosticsScenarioTestsBase
    {
        public OracleDiagnosticsScenarioTests() : base(RealDbDialect.Oracle)
        {
        }
    }

    /// <summary>诊断场景的 SQLite 真库用例（本地文件数据库，恒可用）。</summary>
    [Collection("DiagnosticsScenarioSerial")]
    public class SqliteDiagnosticsScenarioTests : DiagnosticsScenarioTestsBase
    {
        public SqliteDiagnosticsScenarioTests() : base(RealDbDialect.Sqlite)
        {
        }
    }
}
