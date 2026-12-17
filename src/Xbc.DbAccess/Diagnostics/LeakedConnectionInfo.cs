namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// 泄漏连接查询结果。
    /// </summary>
    public sealed class LeakedConnectionInfo
    {
        /// <summary>
        /// 连接追踪信息（含连接 ID、持有时长、借出堆栈等）。
        /// </summary>
        public DbConnectionTrackingInfo TrackingInfo { get; }

        /// <summary>
        /// 提供程序名称。
        /// </summary>
        public string ProviderName { get; }

        /// <summary>
        /// 是否达到严重泄漏阈值；false 表示仅达到可能泄漏阈值。
        /// </summary>
        public bool IsCritical { get; }

        internal LeakedConnectionInfo(DbConnectionTrackingInfo trackingInfo, string providerName, bool isCritical)
        {
            TrackingInfo = trackingInfo ?? throw new ArgumentNullException(nameof(trackingInfo));
            ProviderName = providerName;
            IsCritical = isCritical;
        }
    }
}
