using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// DbAccess 诊断入口，提供诊断参数配置（DI 应用或手动配置）、慢查询告警与连接泄漏查询。
    /// </summary>
    public static class DbAccessDiagnostics
    {
        /// <summary>
        /// 诊断参数静态实例，DI 场景首次解析时应用并校验，非 DI 场景直接修改属性后调用 Validate 校验。
        /// </summary>
        public static DbAccessDiagnosticsOptions Options { get; } = new DbAccessDiagnosticsOptions();

        /// <summary>
        /// 从 DI 容器应用诊断配置，参数拷贝进 <see cref="Options"/> 并校验，容器存在 ILoggerFactory 且日志未配置过时自动接入。
        /// </summary>
        internal static void ApplyFromContainer(IServiceProvider serviceProvider)
        {
            var options = serviceProvider.GetService<IOptions<DbAccessDiagnosticsOptions>>()?.Value;
            if (options != null)
            {
                options.Validate();
                Options.SlowQueryThreshold = options.SlowQueryThreshold;
                Options.PossibleLeakHoldTimeThreshold = options.PossibleLeakHoldTimeThreshold;
                Options.CriticalLeakHoldTimeThreshold = options.CriticalLeakHoldTimeThreshold;
            }

            if (!DbAccessDiagnosticLog.IsConfigured)
            {
                var loggerFactory = serviceProvider.GetService<ILoggerFactory>();
                if (loggerFactory != null)
                    DbAccessDiagnosticLog.Configure(loggerFactory);
            }
        }

        /// <summary>
        /// SQL 执行耗时达到阈值时经诊断日志输出 Warn，阈值未设置（null）时不告警。
        /// </summary>
        /// <param name="operation">操作名称。</param>
        /// <param name="sql">SQL 命令文本。</param>
        /// <param name="duration">执行耗时。</param>
        internal static void WarnIfSlowQuery(string operation, string sql, TimeSpan duration)
        {
            var threshold = Options.SlowQueryThreshold;
            if (threshold.HasValue && duration >= threshold.Value)
            {
                DbAccessDiagnosticLog.Warn(nameof(DbAccessDiagnostics),
                    "SQL 执行耗时 {Duration}ms，达到慢查询阈值 {Threshold}ms：{Operation} {Sql}",
                    duration.TotalMilliseconds, threshold.Value.TotalMilliseconds, operation, sql);
            }
        }

        /// <summary>
        /// 获取所有连接管理器当前泄漏的连接快照，仅统计已启用连接追踪与统计的管理器，如何告警由消费侧决定。
        /// </summary>
        public static IReadOnlyList<LeakedConnectionInfo> GetLeakedConnections()
        {
            var leaks = new List<LeakedConnectionInfo>();
            foreach (var entry in DbAccessManagerRegistry.EnumerateManagers())
            {
                foreach (var info in entry.Manager.ConnectionTracker.FindAll())
                {
                    if (info.IsLeaked(Options.CriticalLeakHoldTimeThreshold))
                        leaks.Add(new LeakedConnectionInfo(info, entry.ProviderName, true));
                    else if (info.IsLeaked(Options.PossibleLeakHoldTimeThreshold))
                        leaks.Add(new LeakedConnectionInfo(info, entry.ProviderName, false));
                }
            }

            return leaks;
        }
    }
}
