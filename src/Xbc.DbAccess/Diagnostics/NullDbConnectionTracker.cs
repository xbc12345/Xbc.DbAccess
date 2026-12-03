namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// 空连接追踪器，所有方法均为空实现，在未启用连接追踪时使用。
    /// </summary>
    internal sealed class NullDbConnectionTracker : IDbConnectionTracker
    {
        private readonly DbConnectionTrackingOptions trackingOptions;

        /// <inheritdoc />
        public DbConnectionTrackingOptions TrackingOptions => trackingOptions;

        /// <summary>
        /// 初始化空连接追踪器。
        /// </summary>
        /// <param name="trackingOptions">连接追踪选项。</param>
        public NullDbConnectionTracker(DbConnectionTrackingOptions trackingOptions)
        {
            this.trackingOptions = trackingOptions;
        }

        /// <inheritdoc />
        public DbConnectionTrackingInfo StartTracking(Guid connectionId, Guid managerId, double acquireDurationMs) => null;

        /// <inheritdoc />
        public void MarkActive(Guid connectionId, string sql = null) { }

        /// <inheritdoc />
        public void MarkRecycled(Guid connectionId) { }

        /// <inheritdoc />
        public void MarkReacquired(Guid connectionId, double acquireDurationMs) { }

        /// <inheritdoc />
        public void EndTracking(Guid connectionId) { }

        /// <inheritdoc />
        public IReadOnlyList<DbConnectionTrackingInfo> FindAll(Predicate<DbConnectionTrackingInfo> predicate = null) => Array.Empty<DbConnectionTrackingInfo>();
    }
}
