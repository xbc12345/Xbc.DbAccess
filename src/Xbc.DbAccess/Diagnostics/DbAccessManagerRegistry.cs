using System.Collections.Concurrent;

namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// 连接管理器注册表（可观测基础设施），管理器由 <see cref="DbAccessFactoryBase"/> 创建后注册、释放前注销，
    /// 指标仪表的池状态采集与泄漏判定、连接诊断的泄漏快照查询均经此遍历。
    /// </summary>
    internal static class DbAccessManagerRegistry
    {
        // 已注册的连接管理器，键为管理器 ID
        private static readonly ConcurrentDictionary<Guid, RegisteredManager> registeredManagers
            = new ConcurrentDictionary<Guid, RegisteredManager>();

        /// <summary>
        /// 注册连接管理器，携带指标 tag 与泄漏判定阈值。
        /// </summary>
        internal static void RegisterManager(
            IInternalDbConnectionManager manager,
            string provider,
            TimeSpan possibleLeakHoldTimeThreshold,
            TimeSpan criticalLeakHoldTimeThreshold)
        {
            registeredManagers[manager.ManagerId] = new RegisteredManager
            {
                Manager = manager,
                ProviderTag = new KeyValuePair<string, object>("provider", provider ?? "unknown"),

                // manager.id 使同 provider 的多个管理器（如读写分离双工厂）在指标上各自独立成序列，
                // 否则仪表样本 label 相同，导出层按同一条序列处理、后写覆盖先写
                ManagerIdTag = new KeyValuePair<string, object>("manager.id", manager.ManagerId.ToString()),
                ProviderName = provider ?? "unknown",
                PossibleLeakHoldTimeThreshold = possibleLeakHoldTimeThreshold,
                CriticalLeakHoldTimeThreshold = criticalLeakHoldTimeThreshold,
            };
        }

        /// <summary>
        /// 注销连接管理器。
        /// </summary>
        internal static void UnregisterManager(Guid managerId)
        {
            registeredManagers.TryRemove(managerId, out _);
        }

        /// <summary>
        /// 遍历已注册的连接管理器（注册表快照）。
        /// </summary>
        internal static IEnumerable<RegisteredManager> EnumerateManagers()
        {
            return registeredManagers.Values;
        }

        /// <summary>
        /// 注册的连接管理器，携带指标 tag 与泄漏判定阈值。
        /// </summary>
        internal sealed class RegisteredManager
        {
            /// <summary>
            /// 连接管理器。
            /// </summary>
            public IInternalDbConnectionManager Manager { get; set; }

            /// <summary>
            /// 提供程序名称 tag。
            /// </summary>
            public KeyValuePair<string, object> ProviderTag { get; set; }

            /// <summary>管理器 ID 的指标 tag。</summary>
            public KeyValuePair<string, object> ManagerIdTag { get; set; }

            /// <summary>
            /// 提供程序名称。
            /// </summary>
            public string ProviderName { get; set; }

            /// <summary>
            /// 可能泄漏连接的持有时长阈值。
            /// </summary>
            public TimeSpan PossibleLeakHoldTimeThreshold { get; set; }

            /// <summary>
            /// 严重泄漏连接的持有时长阈值。
            /// </summary>
            public TimeSpan CriticalLeakHoldTimeThreshold { get; set; }
        }
    }
}
