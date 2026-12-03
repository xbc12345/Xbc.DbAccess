namespace Xbc.DbAccess
{
    /// <summary>
    /// 非池化模式的连接统计信息，每次请求都新建连接，使用完毕后直接释放。
    /// <para>Total* 系列为累计值，单调递增，只计事件发生次数；ActiveConnections 为快照值，在快照瞬间从活动连接集合实时测量。</para>
    /// <para>每个请求恰好一种结局，TotalRequests = TotalCreated + TotalCreateFailed + TotalCancelled。</para>
    /// <para>ActiveConnections = TotalCreated - TotalReleased，活动集合条目的移除与 TotalReleased 递增总是成对发生（管理器销毁路径两者同时静止）。</para>
    /// <para>注意：若 ActiveConnections 持续增长且不随业务量下降而减少，说明存在连接未正确释放（可能泄漏）。</para>
    /// </summary>
    public class DefaultDbConnectionStatistics : IDbConnectionStatistics
    {
        /// <inheritdoc/>
        public long TotalRequests { get; internal set; }

        /// <inheritdoc/>
        public long TotalCreated { get; internal set; }

        /// <inheritdoc/>
        public long TotalCreateFailed { get; internal set; }

        /// <inheritdoc/>
        public long TotalCancelled { get; internal set; }

        /// <inheritdoc/>
        public double CreateFailureRate => TotalRequests - TotalCancelled > 0
            ? (double)TotalCreateFailed / (TotalRequests - TotalCancelled) * 100
            : 0;

        /// <inheritdoc/>
        /// <remarks>未释放率 = (TotalCreated - TotalReleased) / TotalCreated × 100，持续偏高说明存在连接未正确释放。</remarks>
        public long TotalReleased { get; internal set; }

        /// <inheritdoc/>
        /// <remarks>恒等于 ActiveConnections。</remarks>
        public long AliveConnections => ActiveConnections;

        /// <inheritdoc/>
        public int ActiveConnections { get; internal set; }
    }
}
