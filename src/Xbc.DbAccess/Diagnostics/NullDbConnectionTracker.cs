namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// 未启用连接追踪时的空实现，方法均为无操作，仅追踪选项按配置透出。
    /// </summary>
    internal sealed class NullDbConnectionTracker : IDbConnectionTracker
    {
        /// <inheritdoc />
        public void StartTracking(Guid connectionId, Guid managerId) { }

        /// <inheritdoc />
        public void MarkActive(Guid connectionId, string sql = null) { }

        /// <inheritdoc />
        public void MarkRecycled(Guid connectionId) { }

        /// <inheritdoc />
        public void MarkReacquired(Guid connectionId) { }

        /// <inheritdoc />
        public void EndTracking(Guid connectionId) { }

        /// <inheritdoc />
        public IReadOnlyList<DbConnectionTrackingInfo> FindAll(Predicate<DbConnectionTrackingInfo> predicate = null) => Array.Empty<DbConnectionTrackingInfo>();
    }
}
