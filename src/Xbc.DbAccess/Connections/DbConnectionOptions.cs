using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接选项。
    /// </summary>
    public sealed class DbConnectionOptions
    {
        /// <summary>
        /// 连接字符串。
        /// </summary>
        public string ConnectionString { get; set; }

        /// <summary>
        /// 连接池选项。
        /// <para>此选项为框架内建的进程内连接池（借用/归还，归还时连接保持打开），与 ADO.NET 提供程序的原生连接池（连接串 Pooling 开关）是相互独立的两层。</para>
        /// <para>注意：内建池归还连接时保持打开、从不触发提供程序池的归还动作，原生池会被架空且其容量上限会钳制内建池的打开数（超出即打开超时），应二选一。</para>
        /// </summary>
        public DbConnectionPoolOptions PoolOptions { get; set; } = new DbConnectionPoolOptions();

        /// <summary>
        /// 连接追踪选项。
        /// </summary>
        public DbConnectionTrackingOptions ConnectionTrackingOptions { get; set; } = new DbConnectionTrackingOptions();

        /// <summary>
        /// 是否启用连接统计功能，默认值为 false。
        /// </summary>
        public bool EnableStatistics { get; set; }

        /// <summary>
        /// 可能泄漏连接的持有时间阈值，用于 OTel 泄漏指标（possible_leak）判定，默认值为 5 分钟。
        /// </summary>
        public TimeSpan PossibleLeakHoldTimeThreshold { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>
        /// 严重泄漏连接的持有时间阈值，用于 OTel 泄漏指标（critical_leak）判定，默认值为 10 分钟。
        /// <para>此值应大于 <see cref="PossibleLeakHoldTimeThreshold"/>。</para>
        /// </summary>
        public TimeSpan CriticalLeakHoldTimeThreshold { get; set; } = TimeSpan.FromMinutes(10);
    }
}
