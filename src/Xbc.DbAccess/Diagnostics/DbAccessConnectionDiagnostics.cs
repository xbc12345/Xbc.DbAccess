namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// DbAccess 连接诊断入口，提供连接泄漏查询。
    /// </summary>
    public static class DbAccessConnectionDiagnostics
    {
        /// <summary>
        /// 获取所有连接管理器当前泄漏的连接快照（无状态查询）。
        /// <para>仅统计已启用连接追踪与统计的管理器，何时调用与如何告警由消费侧决定。</para>
        /// </summary>
        public static IReadOnlyList<LeakedConnectionInfo> GetLeakedConnections()
        {
            var leaks = new List<LeakedConnectionInfo>();
            foreach (var entry in DbAccessManagerRegistry.EnumerateManagers())
            {
                foreach (var info in entry.Manager.ConnectionTracker.FindAll())
                {
                    if (info.IsLeaked(entry.CriticalLeakHoldTimeThreshold))
                        leaks.Add(new LeakedConnectionInfo(info, entry.ProviderName, true));
                    else if (info.IsLeaked(entry.PossibleLeakHoldTimeThreshold))
                        leaks.Add(new LeakedConnectionInfo(info, entry.ProviderName, false));
                }
            }

            return leaks;
        }
    }
}
