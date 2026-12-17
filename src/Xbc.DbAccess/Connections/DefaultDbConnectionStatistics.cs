using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 非池化模式的连接统计信息。
    /// </summary>
    public class DefaultDbConnectionStatistics : IDbConnectionStatistics
    {
        /// <inheritdoc/>
        /// <remarks>TotalRequests = TotalCreated + TotalCreateFailed + TotalCancelled。</remarks>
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
        /// <remarks>即通过 <see cref="IDbConnectionManager.Release(DbConnection)"/> 或 Dispose 方法释放的连接数。</remarks>
        public long TotalReleased { get; internal set; }

        /// <inheritdoc/>
        /// <remarks>AliveConnections = ActiveConnections。</remarks>
        public long AliveConnections => ActiveConnections;

        /// <inheritdoc/>
        public int ActiveConnections { get; internal set; }
    }
}
