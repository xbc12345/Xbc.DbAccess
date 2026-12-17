namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接统计信息接口，定义连接管理器对外提供的公共统计属性。
    /// </summary>
    public interface IDbConnectionStatistics
    {
        /// <summary>
        /// 请求的连接总数（累计值）。每次调用 <see cref="IDbConnectionManager.GetOrCreateAsync(CancellationToken)"/> 时递增。
        /// </summary>
        long TotalRequests { get; }

        /// <summary>
        /// 创建的连接总数（累计值）。每次成功创建新连接时递增。
        /// </summary>
        long TotalCreated { get; }

        /// <summary>
        /// 创建失败的连接总数（累计值）。每次创建连接抛出异常时递增。
        /// </summary>
        long TotalCreateFailed { get; }

        /// <summary>
        /// 取消的请求数（累计值）。
        /// </summary>
        long TotalCancelled { get; }

        /// <summary>
        /// 创建失败率（百分比）。
        /// </summary>
        double CreateFailureRate { get; }

        /// <summary>
        /// 释放的连接总数（累计值）。
        /// </summary>
        long TotalReleased { get; }

        /// <summary>
        /// 存活连接数（快照值）。
        /// </summary>
        long AliveConnections { get; }

        /// <summary>
        /// 活动连接数（快照值）。
        /// </summary>
        int ActiveConnections { get; }
    }
}
