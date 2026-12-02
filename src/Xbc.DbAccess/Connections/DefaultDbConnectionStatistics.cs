namespace Xbc.DbAccess
{
    /// <summary>
    /// 非池化模式的数据库连接统计信息，每次请求都新建连接，使用完毕后直接释放。
    /// </summary>
    /// <remarks>
    /// <para>Total* 系列为累计值，单调递增，只计事件发生次数；<see cref="ActiveConnections"/> 为快照值，在快照瞬间从活动连接集合实时测量。</para>
    /// <para>每个请求恰好一种结局，<see cref="TotalRequests"/> 恒等于 <see cref="TotalCreated"/> 与 <see cref="TotalCreateFailed"/> 之和。</para>
    /// <para><see cref="ActiveConnections"/> 恒等于 <see cref="TotalCreated"/> 与 <see cref="TotalReleased"/> 之差，活动集合条目的移除与 <see cref="TotalReleased"/> 递增总是成对发生（管理器销毁路径两者同时静止）；若该差值持续增长且不随业务量下降而减少，说明存在连接未正确释放（可能泄漏）。</para>
    /// </remarks>
    public class DefaultDbConnectionStatistics : IDbConnectionStatistics
    {
        /// <inheritdoc/>
        public long TotalRequests { get; internal set; }

        /// <inheritdoc/>
        /// <remarks>
        /// 新建连接成功占比（百分比）= 100 - <see cref="CreateFailureRate"/>。
        /// </remarks>
        public long TotalCreated { get; internal set; }

        /// <inheritdoc/>
        public long TotalCreateFailed { get; internal set; }

        /// <inheritdoc/>
        public double CreateFailureRate => TotalRequests > 0 ? (double)TotalCreateFailed / TotalRequests * 100 : 0;

        /// <inheritdoc/>
        /// <remarks>
        /// 连接释放/销毁时递增（与活动集合条目的移除成对发生），与 <see cref="TotalCreated"/> 的关系见类摘要的恒等式；
        /// 未释放率 = (<see cref="TotalCreated"/> - <see cref="TotalReleased"/>) / <see cref="TotalCreated"/> × 100。
        /// </remarks>
        public long TotalReleased { get; internal set; }

        /// <inheritdoc/>
        /// <remarks>
        /// 等于 <see cref="ActiveConnections"/>；若此值持续增长且不随业务量下降而减少，可能存在连接泄漏。
        /// </remarks>
        public long AliveConnections => ActiveConnections;

        /// <inheritdoc/>
        /// <remarks>
        /// 正在使用的连接数（快照值）；若持续增长且不随业务量下降而减少，可能存在连接泄漏。
        /// </remarks>
        public int ActiveConnections { get; internal set; }

        /// <inheritdoc/>
        public long TotalCancelled => 0;
    }
}
