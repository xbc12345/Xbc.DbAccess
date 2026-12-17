namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// 连接追踪器接口，记录连接从创建到释放的状态转换，用于连接泄漏检测与使用情况分析。
    /// </summary>
    internal interface IDbConnectionTracker
    {
        /// <summary>
        /// 为新建连接建立追踪记录，作为后续状态标记与泄漏检测的基础。
        /// </summary>
        void StartTracking(Guid connectionId, Guid managerId);

        /// <summary>
        /// 记录连接正在执行命令及其 SQL，用于追踪快照展示。
        /// </summary>
        void MarkActive(Guid connectionId, string sql = null);

        /// <summary>
        /// 记录连接归还入池。
        /// </summary>
        void MarkRecycled(Guid connectionId);

        /// <summary>
        /// 记录连接被再次借出复用，刷新借出起点供泄漏持有时长计算。
        /// </summary>
        void MarkReacquired(Guid connectionId);

        /// <summary>
        /// 写入释放终态并移除追踪记录，连接不再参与泄漏检测。
        /// </summary>
        void EndTracking(Guid connectionId);

        /// <summary>
        /// 获取所有追踪中的连接列表。
        /// </summary>
        IReadOnlyList<DbConnectionTrackingInfo> FindAll(Predicate<DbConnectionTrackingInfo> predicate = null);
    }
}
