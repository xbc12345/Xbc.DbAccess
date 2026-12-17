namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// 连接追踪选项。
    /// </summary>
    public sealed class DbConnectionTrackingOptions
    {
        /// <summary>
        /// 是否启用连接追踪，默认值为 false。
        /// </summary>
        public bool Enabled { get; set; }

        /// <summary>
        /// 开启后记录借出连接时的调用方堆栈，供泄漏定位（有性能开销）。
        /// </summary>
        public bool RecordStackTrace { get; set; }

        /// <summary>
        /// 可能泄漏连接的持有时长阈值，用于 OTel 泄漏指标（possible_leak）判定，默认值为 5 分钟。
        /// </summary>
        public TimeSpan PossibleLeakHoldTimeThreshold { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>
        /// 严重泄漏连接的持有时长阈值，用于 OTel 泄漏指标（critical_leak）判定，默认值为 10 分钟。
        /// <para>此值应大于 <see cref="PossibleLeakHoldTimeThreshold"/>。</para>
        /// </summary>
        public TimeSpan CriticalLeakHoldTimeThreshold { get; set; } = TimeSpan.FromMinutes(10);

        /// <summary>
        /// 校验数值约束，非法配置抛出异常。
        /// </summary>
        public void Validate()
        {
            if (PossibleLeakHoldTimeThreshold <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(PossibleLeakHoldTimeThreshold), PossibleLeakHoldTimeThreshold, "可能连接泄漏的持有时长阈值不能小于等于 TimeSpan.Zero。");

            if (CriticalLeakHoldTimeThreshold <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(CriticalLeakHoldTimeThreshold), CriticalLeakHoldTimeThreshold, "严重连接泄漏的持有时长阈值不能小于等于 TimeSpan.Zero。");

            if (CriticalLeakHoldTimeThreshold < PossibleLeakHoldTimeThreshold)
                throw new ArgumentOutOfRangeException(nameof(CriticalLeakHoldTimeThreshold), CriticalLeakHoldTimeThreshold, $"严重泄漏阈值不能小于可能泄漏阈值，否则泄漏分级失效。");
        }
    }
}
