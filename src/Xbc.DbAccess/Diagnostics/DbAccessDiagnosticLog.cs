using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// DbAccess 内部诊断日志，消息格式为 "[类名] 消息"，经 <see cref="Configure"/> 接入 <see cref="ILoggerFactory"/> 后路由到结构化日志，未配置时不输出。
    /// </summary>
    public static class DbAccessDiagnosticLog
    {
        private const string LoggerCategory = "Xbc.DbAccess";
        private static volatile ILogger logger;

        private static volatile bool configured;

        /// <summary>
        /// 是否已配置日志路由。
        /// </summary>
        internal static bool IsConfigured => configured;

        /// <summary>
        /// 慢查询告警阈值，null 表示禁用。
        /// </summary>
        public static TimeSpan? SlowQueryThreshold { get; set; }

        /// <summary>
        /// 接入日志工厂，此后内部诊断日志路由到该工厂创建的 ILogger，日志类别为 "Xbc.DbAccess"。
        /// </summary>
        public static void Configure(ILoggerFactory loggerFactory)
        {
            logger = loggerFactory?.CreateLogger(LoggerCategory);
            configured = true;
        }

        /// <summary>
        /// 从 DI 容器应用慢查询阈值和日志工厂，日志工厂仅在未配置过时接入。
        /// </summary>
        internal static void ApplyFromContainer(IServiceProvider serviceProvider)
        {
            var options = serviceProvider.GetService<IOptions<DbAccessMetricsOptions>>()?.Value;
            if (options?.SlowQueryThreshold != null)
                SlowQueryThreshold = options.SlowQueryThreshold;

            if (!IsConfigured)
            {
                var loggerFactory = serviceProvider.GetService<ILoggerFactory>();
                if (loggerFactory != null)
                    Configure(loggerFactory);
            }
        }

#if DEBUG
        /// <summary>
        /// 重置为未配置状态，仅供测试隔离使用。
        /// </summary>
        internal static void ResetForTest()
        {
            logger = null;
            configured = false;
        }
#endif

        /// <summary>
        /// 输出 WARN 级别的日志。
        /// </summary>
        /// <param name="source">来源类名。</param>
        /// <param name="message">消息模板。</param>
        /// <param name="args">模板参数。</param>
        internal static void Warn(string source, string message, params object[] args)
        {
            logger?.LogWarning("[{Source}] " + message, PrependSource(source, args));
        }

        /// <summary>
        /// 输出 ERROR 级别的日志。
        /// </summary>
        /// <param name="source">来源类名。</param>
        /// <param name="message">消息模板。</param>
        /// <param name="args">模板参数。</param>
        internal static void Error(string source, string message, params object[] args)
        {
            logger?.LogError("[{Source}] " + message, PrependSource(source, args));
        }

        /// <summary>
        /// 将来源类名前置到模板参数数组，与模板首占位符 {Source} 对应。
        /// </summary>
        private static object[] PrependSource(string source, object[] args)
        {
            var merged = new object[args.Length + 1];
            merged[0] = source;
            Array.Copy(args, 0, merged, 1, args.Length);
            return merged;
        }

        /// <summary>
        /// 耗时达到阈值时输出 Warn 日志（操作名、SQL 文本与耗时）；阈值未设置时不操作。
        /// </summary>
        /// <param name="operation">操作名称。</param>
        /// <param name="sql">SQL 命令文本。</param>
        /// <param name="duration">执行耗时。</param>
        internal static void WarnIfSlowQuery(string operation, string sql, TimeSpan duration)
        {
            var threshold = SlowQueryThreshold;
            if (threshold.HasValue && duration >= threshold.Value)
            {
                Warn(nameof(DbAccessDiagnosticLog),
                  "SQL 执行耗时 {Duration}ms，达到慢查询阈值 {Threshold}ms：{Operation} {Sql}",
                  duration.TotalMilliseconds, threshold.Value.TotalMilliseconds, operation, sql);
            }
        }
    }
}
