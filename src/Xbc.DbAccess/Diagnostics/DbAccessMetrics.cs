using System.Data.Common;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// DbAccess 指标采集器，基于 <see cref="Meter"/> 发布 SQL 执行、连接获取与连接池状态指标；
    /// 指标名采用库自有前缀，维度命名、错误维度与单位遵循 OpenTelemetry 语义约定。
    /// 泄漏判定只发布指标数据，告警条件由消费侧定义。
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
        /// 当前活动连接数指标名称（可观测仪表）。
        /// </summary>
        public const string PoolActiveConnectionsMetricName = "xbc.dbaccess.pool.active_connections";

        /// <summary>
        /// 当前空闲连接数指标名称（可观测仪表，仅连接池模式的管理器上报）。
        /// </summary>
        public const string PoolIdleConnectionsMetricName = "xbc.dbaccess.pool.idle_connections";

        /// <summary>
        /// 连接池最大容量指标名称（可观测仪表，仅连接池模式的管理器上报）。
        /// </summary>
        public const string PoolMaxSizeMetricName = "xbc.dbaccess.pool.max_size";

        /// <summary>
        /// 可能泄漏的连接数指标名称（可观测仪表），统计持有时间超过可能泄漏阈值（默认 5 分钟）的借出连接数。
        /// </summary>
        public const string PossibleLeakConnectionsMetricName = "xbc.dbaccess.connection.possible_leak";

        /// <summary>
        /// 严重泄漏的连接数指标名称（可观测仪表），统计持有时间超过严重泄漏阈值（默认 10 分钟）的借出连接数。
        /// </summary>
        public const string CriticalLeakConnectionsMetricName = "xbc.dbaccess.connection.critical_leak";

        /// <summary>
        /// 慢查询告警阈值，计时方式与 <see cref="SqlDurationMetricName"/> 指标一致，不含连接获取时间，默认值为 null（表示禁用）。
        /// </summary>
        public static TimeSpan? SlowQueryThreshold { get; set; }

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
            meter.CreateObservableGauge(PoolActiveConnectionsMetricName, ObservePoolActiveConnections, null, "当前活动连接数");
            meter.CreateObservableGauge(PoolIdleConnectionsMetricName, ObservePoolIdleConnections, null, "当前空闲连接数");
            meter.CreateObservableGauge(PossibleLeakConnectionsMetricName, ObservePossibleLeakConnections, null, "可能泄漏的连接数");
            meter.CreateObservableGauge(CriticalLeakConnectionsMetricName, ObserveCriticalLeakConnections, null, "严重泄漏的连接数");
        }

        /// <summary>
        /// 从 DI 容器读取慢查询阈值，仅在已配置时应用。
        /// </summary>
        /// <param name="serviceProvider">服务提供器。</param>
        internal static void ApplyFromContainer(IServiceProvider serviceProvider)
        {
            // 慢查询阈值：options 未配置（无 IOptions 服务）或阈值为 null（禁用）时不覆盖当前静态值
            var options = serviceProvider.GetService<IOptions<DbAccessMetricsOptions>>()?.Value;
            if (options?.SlowQueryThreshold != null)
                SlowQueryThreshold = options.SlowQueryThreshold;
        }

        /// <summary>
        /// 从 <see cref="DbProviderFactory"/> 解析提供程序名称，工厂类型名去掉 Factory 后缀（如 MySqlClientFactory → MySqlClient），不以 Factory 结尾时原样返回，工厂为 null 时返回 unknown。
        /// </summary>
        /// <param name="providerFactory">数据库提供程序工厂。</param>
        internal static string GetProviderName(DbProviderFactory providerFactory)
        {
            var typeName = providerFactory?.GetType().Name;
            if (string.IsNullOrEmpty(typeName))
                return "unknown";

            return typeName.EndsWith("Factory", StringComparison.Ordinal)
                ? typeName.Substring(0, typeName.Length - "Factory".Length)
                : typeName;
        }

        /// <summary>
        /// 记录一次连接获取耗时。
        /// </summary>
        /// <param name="provider">提供程序名称。</param>
        /// <param name="exception">失败时的获取异常（error.type 维度取其类型完整名称）；成功传 null 不设该维度。</param>
        /// <param name="durationSeconds">连接获取耗时（秒）。</param>
        internal static void RecordConnectionAcquire(string provider, Exception exception, double durationSeconds)
        {
            var errorType = exception?.GetType().FullName;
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
        /// <param name="operation">操作名称（如 ExecuteNonQuery）。</param>
        /// <param name="exception">失败时的执行异常（error.type 维度取其类型完整名称）；成功传 null 不设该维度。</param>
        /// <param name="durationSeconds">执行耗时（秒）。</param>
        internal static void RecordSqlExecution(string provider, string operation, Exception exception, double durationSeconds)
        {
            var errorType = exception?.GetType().FullName;
            var providerTag = new KeyValuePair<string, object>("provider", provider);
            var operationTag = new KeyValuePair<string, object>("operation", operation);
            var tags = errorType == null
                ? new[] { providerTag, operationTag }
                : new[] { providerTag, operationTag, new KeyValuePair<string, object>("error.type", errorType) };

            SqlCount.Add(1, tags);
            SqlDuration.Record(durationSeconds, tags);
        }

        /// <summary>
        /// 耗时达到阈值时输出 Warn 日志（操作名、SQL 文本与耗时）；阈值未设置时不操作。
        /// </summary>
        /// <param name="operation">操作名称（如 ExecuteNonQueryAsync）。</param>
        /// <param name="sql">SQL 命令文本（参数化占位符形式，不含参数值）。</param>
        /// <param name="duration">执行耗时。</param>
        internal static void WarnIfSlowQuery(string operation, string sql, TimeSpan duration)
        {
            var threshold = SlowQueryThreshold;
            if (threshold.HasValue && duration >= threshold.Value)
            {
                DbAccessDiagnosticLog.Warn(nameof(DbAccessMetrics),
                  "SQL 执行耗时 {Duration}ms，达到慢查询阈值 {Threshold}ms：{Operation} {Sql}",
                  duration.TotalMilliseconds, threshold.Value.TotalMilliseconds, operation, sql);
            }
        }

        /// <summary>
        /// 采集连接池最大容量（仅连接池模式的管理器上报）。
        /// </summary>
        internal static IEnumerable<Measurement<int>> ObservePoolMaxSize()
        {
            foreach (var entry in DbAccessManagerRegistry.EnumerateManagers())
            {
                if (TryGetStatistics(entry.Manager) is PoolingDbConnectionStatistics pooling)
                    yield return new Measurement<int>(pooling.MaxPoolSize, entry.ProviderTag, entry.ManagerIdTag);
            }
        }

        /// <summary>
        /// 采集当前活动连接数（每个已注册管理器一条测量）。
        /// </summary>
        internal static IEnumerable<Measurement<int>> ObservePoolActiveConnections()
        {
            foreach (var entry in DbAccessManagerRegistry.EnumerateManagers())
            {
                var statistics = TryGetStatistics(entry.Manager);
                if (statistics != null)
                    yield return new Measurement<int>(statistics.ActiveConnections, entry.ProviderTag, entry.ManagerIdTag);
            }
        }

        /// <summary>
        /// 采集当前空闲连接数（仅连接池模式的管理器上报）。
        /// </summary>
        internal static IEnumerable<Measurement<int>> ObservePoolIdleConnections()
        {
            foreach (var entry in DbAccessManagerRegistry.EnumerateManagers())
            {
                if (TryGetStatistics(entry.Manager) is PoolingDbConnectionStatistics pooling)
                    yield return new Measurement<int>(pooling.IdleConnections, entry.ProviderTag, entry.ManagerIdTag);
            }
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
        /// 采集可能泄漏的连接数。
        /// </summary>
        internal static IEnumerable<Measurement<int>> ObservePossibleLeakConnections()
        {
            foreach (var entry in DbAccessManagerRegistry.EnumerateManagers())
            {
                var leakCount = CountLeaks(entry.Manager, entry.PossibleLeakHoldTimeThreshold);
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
                var leakCount = CountLeaks(entry.Manager, entry.CriticalLeakHoldTimeThreshold);
                yield return new Measurement<int>(leakCount, entry.ProviderTag, entry.ManagerIdTag);
            }
        }

        /// <summary>
        /// 按持有时间阈值统计借出未还的泄漏连接数。
        /// </summary>
        private static int CountLeaks(IInternalDbConnectionManager manager, TimeSpan threshold)
        {
            // FindAll 已返回物化列表，直接取 Count，不再额外 ToList 分配
            return manager.ConnectionTracker.FindAll(x => x.IsLeaked(threshold)).Count;
        }
    }
}
