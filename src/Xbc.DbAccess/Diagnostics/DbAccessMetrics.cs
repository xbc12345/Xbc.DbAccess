using System.Data.Common;
using System.Diagnostics.Metrics;

namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// DbAccess 指标采集器，基于 <see cref="Meter"/> 发布 SQL 执行、连接获取与连接池状态指标，
    /// 指标名带 xbc.dbaccess 前缀，维度命名、错误维度与单位遵循 OpenTelemetry 语义约定；
    /// 连接泄漏判定只发布指标数据，告警条件由消费侧定义。
    /// </summary>
    public static class DbAccessMetrics
    {
        /// <summary>
        /// Meter 名称。
        /// </summary>
        public const string MeterName = "Xbc.DbAccess";

        /// <summary>
        /// SQL 执行耗时指标名称（直方图，秒）。
        /// </summary>
        public const string SqlDurationMetricName = "xbc.dbaccess.sql.duration";

        /// <summary>
        /// SQL 执行计数指标名称（计数器）。
        /// </summary>
        public const string SqlCountMetricName = "xbc.dbaccess.sql.count";

        /// <summary>
        /// 连接获取耗时指标名称（直方图，秒）。
        /// </summary>
        public const string ConnectionAcquireMetricName = "xbc.dbaccess.connection.acquire";

        /// <summary>
        /// 当前活动连接数指标名称（可观测仪表，池化与非池化管理器均上报）。
        /// </summary>
        public const string ActiveConnectionsMetricName = "xbc.dbaccess.connection.active_connections";

        /// <summary>
        /// 当前空闲连接数指标名称（可观测仪表，仅连接池模式的管理器上报）。
        /// </summary>
        public const string PoolIdleConnectionsMetricName = "xbc.dbaccess.pool.idle_connections";

        /// <summary>
        /// 连接池最大容量指标名称（可观测仪表，仅连接池模式的管理器上报）。
        /// </summary>
        public const string PoolMaxSizeMetricName = "xbc.dbaccess.pool.max_size";

        /// <summary>
        /// 可能泄漏的连接数指标名称（可观测仪表），统计持有时长超过可能泄漏阈值（默认 5 分钟）的借出连接数。
        /// </summary>
        public const string PossibleLeakConnectionsMetricName = "xbc.dbaccess.connection.possible_leak";

        /// <summary>
        /// 严重泄漏的连接数指标名称（可观测仪表），统计持有时长超过严重泄漏阈值（默认 10 分钟）的借出连接数。
        /// </summary>
        public const string CriticalLeakConnectionsMetricName = "xbc.dbaccess.connection.critical_leak";

        private static readonly Meter meter = new Meter(MeterName);

        /// <summary>
        /// SQL 执行耗时直方图（秒），tag 为 provider / operation / error.type（失败时）。
        /// </summary>
        public static Histogram<double> SqlDuration { get; }
            = meter.CreateHistogram<double>(SqlDurationMetricName, "s", "SQL 执行耗时");

        /// <summary>
        /// SQL 执行计数器，tag 为 provider / operation / error.type（失败时）。
        /// </summary>
        public static Counter<long> SqlCount { get; }
            = meter.CreateCounter<long>(SqlCountMetricName, null, "SQL 执行次数");

        /// <summary>
        /// 连接获取耗时直方图（秒），tag 为 provider / error.type（失败时）。
        /// </summary>
        public static Histogram<double> ConnectionAcquire { get; }
            = meter.CreateHistogram<double>(ConnectionAcquireMetricName, "s", "连接获取耗时");

        // 池状态与泄漏仪表为回调拉模式，创建即注册进 Meter，无需保留仪表引用
        static DbAccessMetrics()
        {
            meter.CreateObservableGauge(PoolMaxSizeMetricName, ObservePoolMaxSize, null, "连接池最大容量");
            meter.CreateObservableGauge(ActiveConnectionsMetricName, ObserveActiveConnections, null, "当前活动连接数");
            meter.CreateObservableGauge(PoolIdleConnectionsMetricName, ObservePoolIdleConnections, null, "当前空闲连接数");
            meter.CreateObservableGauge(PossibleLeakConnectionsMetricName, ObservePossibleLeakConnections, null, "可能泄漏的连接数");
            meter.CreateObservableGauge(CriticalLeakConnectionsMetricName, ObserveCriticalLeakConnections, null, "严重泄漏的连接数");
        }

        /// <summary>
        /// 从 <see cref="DbProviderFactory"/> 解析提供程序名称，工厂类型名去掉 Factory 后缀（如 MySqlClientFactory → MySqlClient），不以 Factory 结尾时原样返回。
        /// </summary>
        internal static string GetProviderName(DbProviderFactory providerFactory)
        {
            var typeName = providerFactory.GetType().Name;
            return typeName.EndsWith("Factory", StringComparison.Ordinal)
                ? typeName.Substring(0, typeName.Length - "Factory".Length)
                : typeName;
        }

        /// <summary>
        /// 记录一次连接获取耗时。
        /// </summary>
        /// <param name="provider">提供程序名称。</param>
        /// <param name="durationSeconds">连接获取耗时（秒）。</param>
        /// <param name="exception">失败时的异常。</param>
        internal static void RecordConnectionAcquire(string provider, double durationSeconds, Exception exception = null)
        {
            var errorType = exception?.GetType().FullName;// 类型完整名称作为 error.type 维度
            var providerTag = new KeyValuePair<string, object>("provider", provider);
            var tags = errorType == null
                ? new[] { providerTag }
                : new[] { providerTag, new KeyValuePair<string, object>("error.type", errorType) };

            ConnectionAcquire.Record(durationSeconds, tags);
        }

        /// <summary>
        /// 记录一次 SQL 执行（执行次数 + 执行耗时）。
        /// </summary>
        /// <param name="provider">提供程序名称。</param>
        /// <param name="operation">操作名称。</param>
        /// <param name="durationSeconds">执行耗时（秒）。</param>
        /// <param name="exception">失败时的异常。</param>
        internal static void RecordSqlExecution(string provider, string operation, double durationSeconds, Exception exception = null)
        {
            var errorType = exception?.GetType().FullName;// 类型完整名称作为 error.type 维度
            var providerTag = new KeyValuePair<string, object>("provider", provider);
            var operationTag = new KeyValuePair<string, object>("operation", operation);
            var tags = errorType == null
                ? new[] { providerTag, operationTag }
                : new[] { providerTag, operationTag, new KeyValuePair<string, object>("error.type", errorType) };

            SqlCount.Add(1, tags);
            SqlDuration.Record(durationSeconds, tags);
        }

        /// <summary>
        /// 读取管理器统计快照，管理器正处释放中时（仪表回调与工厂释放并发，回调可能已持有注销前的
        /// 管理器快照）返回 null 跳过测量，不让 <see cref="ObjectDisposedException"/> 传播给消费侧采集循环。
        /// </summary>
        private static IDbConnectionStatistics TryGetStatistics(IInternalDbConnectionManager manager)
        {
            try
            {
                return manager.GetStatistics();
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
        }

        /// <summary>
        /// 采集连接池最大容量。
        /// </summary>
        internal static IEnumerable<Measurement<int>> ObservePoolMaxSize()
        {
            foreach (var entry in DbAccessManagerRegistry.EnumerateManagers())
            {
                var statistics = TryGetStatistics(entry.Manager);
                if (statistics is PoolingDbConnectionStatistics poolingStatistics)
                    yield return new Measurement<int>(poolingStatistics.MaxPoolSize, entry.ProviderTag, entry.ManagerIdTag);
            }
        }

        /// <summary>
        /// 采集当前活动连接数。
        /// </summary>
        internal static IEnumerable<Measurement<int>> ObserveActiveConnections()
        {
            foreach (var entry in DbAccessManagerRegistry.EnumerateManagers())
            {
                var statistics = TryGetStatistics(entry.Manager);
                if (statistics != null)
                    yield return new Measurement<int>(statistics.ActiveConnections, entry.ProviderTag, entry.ManagerIdTag);
            }
        }

        /// <summary>
        /// 采集当前空闲连接数。
        /// </summary>
        internal static IEnumerable<Measurement<int>> ObservePoolIdleConnections()
        {
            foreach (var entry in DbAccessManagerRegistry.EnumerateManagers())
            {
                var statistics = TryGetStatistics(entry.Manager);
                if (statistics is PoolingDbConnectionStatistics poolingStatistics)
                    yield return new Measurement<int>(poolingStatistics.IdleConnections, entry.ProviderTag, entry.ManagerIdTag);
            }
        }

        /// <summary>
        /// 采集可能泄漏的连接数。
        /// </summary>
        internal static IEnumerable<Measurement<int>> ObservePossibleLeakConnections()
        {
            foreach (var entry in DbAccessManagerRegistry.EnumerateManagers())
            {
                var tracker = entry.Manager.ConnectionTracker;
                var leakCount = tracker.FindAll(x => x.IsLeaked(DbAccessDiagnostics.Options.PossibleLeakHoldTimeThreshold)).Count;
                yield return new Measurement<int>(leakCount, entry.ProviderTag, entry.ManagerIdTag);
            }
        }

        /// <summary>
        /// 采集严重泄漏的连接数。
        /// </summary>
        internal static IEnumerable<Measurement<int>> ObserveCriticalLeakConnections()
        {
            foreach (var entry in DbAccessManagerRegistry.EnumerateManagers())
            {
                var tracker = entry.Manager.ConnectionTracker;
                var leakCount = tracker.FindAll(x => x.IsLeaked(DbAccessDiagnostics.Options.CriticalLeakHoldTimeThreshold)).Count;
                yield return new Measurement<int>(leakCount, entry.ProviderTag, entry.ManagerIdTag);
            }
        }
    }
}
