using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 池化模式的连接统计信息。
    /// </summary>
    public class PoolingDbConnectionStatistics : IDbConnectionStatistics
    {
        /// <inheritdoc/>
        /// <remarks>TotalRequests = TotalCreated + TotalCreateFailed + TotalCancelled + TotalHits + TotalExhausted。</remarks>
        public long TotalRequests { get; internal set; }

        /// <inheritdoc/>
        public long TotalCreated { get; internal set; }

        /// <inheritdoc/>
        public long TotalCreateFailed { get; internal set; }

        /// <inheritdoc/>
        public long TotalCancelled { get; internal set; }

        /// <inheritdoc/>
        /// <remarks>CreateFailureRate = TotalCreateFailed / (TotalCreated + TotalCreateFailed) × 100。</remarks>
        public double CreateFailureRate => TotalCreated + TotalCreateFailed > 0
            ? (double)TotalCreateFailed / (TotalCreated + TotalCreateFailed) * 100
            : 0;

        /// <inheritdoc/>
        /// <remarks>仅统计非活动连接的实际销毁（定时清理；取空闲连接时超龄、取消或激活失败；归还时超龄或会话重置失败），
        /// 活动连接直接销毁与释放中清理不计入。</remarks>
        public long TotalReleased { get; internal set; }

        /// <inheritdoc/>
        /// <remarks>AliveConnections = ActiveConnections + IdleConnections。</remarks>
        public long AliveConnections => ActiveConnections + IdleConnections;

        /// <inheritdoc/>
        public int ActiveConnections { get; internal set; }

        #region 连接池专属属性
        /// <summary>
        /// 最小连接池大小（配置值）。
        /// </summary>
        public int MinPoolSize { get; internal set; }

        /// <summary>
        /// 最大连接池大小（配置值）。
        /// </summary>
        public int MaxPoolSize { get; internal set; }

        /// <summary>
        /// 空闲连接数（快照值）。
        /// <para>若空闲数长期为 0 且 TotalExhausted 持续增长，说明池容量不足。</para>
        /// </summary>
        public int IdleConnections { get; internal set; }

        /// <summary>
        /// 连接池使用率（百分比）。
        /// <para>PoolUsageRate = ActiveConnections / MaxPoolSize × 100；若持续高于指定阈值则表明池容量不足。</para>
        /// </summary>
        public double PoolUsageRate => MaxPoolSize > 0 ? (double)ActiveConnections / MaxPoolSize * 100 : 0;

        /// <summary>
        /// 池容量利用率（百分比）。
        /// <para>PoolCapacityRate = AliveConnections / MaxPoolSize × 100；与 PoolUsageRate 不同，此指标包含空闲连接。</para>
        /// </summary>
        public double PoolCapacityRate => MaxPoolSize > 0 ? (double)AliveConnections / MaxPoolSize * 100 : 0;

        /// <summary>
        /// 总命中次数（累计值）。每次从空闲队列成功获取连接时递增（含直接命中和排队后命中）。
        /// </summary>
        public long TotalHits { get; internal set; }

        /// <summary>
        /// 连接池命中率（百分比）。
        /// <para>HitRate = TotalHits / TotalRequests × 100；命中率低说明频繁创建新连接，可能是池容量不足或连接生命周期过短。</para>
        /// </summary>
        public double HitRate => TotalRequests > 0 ? (double)TotalHits / TotalRequests * 100 : 0;

        /// <summary>
        /// 连接池耗尽次数（累计值）。每次请求连接时池已满且等待超时时递增。
        /// <para>任何大于 0 的值都值得关注，配合 PoolUsageRate 可判断是偶发还是容量不足。</para>
        /// </summary>
        public long TotalExhausted { get; internal set; }

        /// <summary>
        /// 回收的连接数（累计值）。每次活动连接被归还到空闲队列时递增。
        /// <para>即通过 <see cref="IDbConnectionManager.Release(DbConnection)"/> 或 Dispose 方法回收的连接数，与 TotalHits 应长期趋于平衡。</para>
        /// </summary>
        public long TotalRecycled { get; internal set; }

        /// <summary>
        /// 排队请求数（累计值）。每次请求进入等待状态时递增。
        /// <para>排队只标记等待过程，请求稍后仍会以命中、创建、取消或耗尽之一收场，
        /// 排队后命中的请求会在 TotalQueued 与 TotalHits 各计一次，两者并非互斥。</para>
        /// </summary>
        public long TotalQueued { get; internal set; }

        /// <summary>
        /// 请求排队率（百分比）。
        /// <para>QueueRate = TotalQueued / TotalRequests × 100；100 - QueueRate 为未经等待的请求占比。</para>
        /// </summary>
        public double QueueRate => TotalRequests > 0 ? (double)TotalQueued / TotalRequests * 100 : 0;

        /// <summary>
        /// 排队等待阶段取消的请求数（累计值）。
        /// <para>排队等待期间令牌取消时递增，此时未接触任何连接，无销毁成本。</para>
        /// </summary>
        public long TotalCancelledWhileQueued { get; internal set; }

        /// <summary>
        /// 因借用者取消而销毁的连接数（累计值）。
        /// <para>正在打开或健康检查的空闲连接、正在新建的连接会因借用者取消而销毁，每次取消至多销毁一条，其余空闲连接不受影响。
        /// 与 TotalCancelledWhileQueued 相加恰为 TotalCancelled；排查 TotalReleased 增长时用它区分销毁源自取消还是清理策略。</para>
        /// </summary>
        public long TotalDestroyedByCancellation { get; internal set; }
        #endregion
    }
}
