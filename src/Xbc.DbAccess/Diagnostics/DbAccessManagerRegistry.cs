using System.Collections.Concurrent;

namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// 连接管理器注册表（可观测基础设施），工厂创建管理器后注册、释放前注销。
    /// 指标仪表的池状态采集与泄漏判定、连接诊断的泄漏快照查询均经此遍历注册的管理器。
    /// </summary>
    internal static class DbAccessManagerRegistry
    {
        // 已注册的连接管理器，键为管理器 ID
        private static readonly ConcurrentDictionary<Guid, RegisteredManager> registeredManagers
            = new ConcurrentDictionary<Guid, RegisteredManager>();

        /// <summary>
        /// 注册连接管理器，由工厂创建管理器后调用。
        /// </summary>
        /// <param name="manager">连接管理器。</param>
        /// <param name="provider">提供程序名称，作为指标 tag。</param>
        /// <param name="possibleLeakHoldTimeThreshold">可能泄漏的持有时间阈值。</param>
        /// <param name="criticalLeakHoldTimeThreshold">严重泄漏的持有时间阈值。</param>
        internal static void RegisterManager(
            IInternalDbConnectionManager manager,
            string provider,
            TimeSpan possibleLeakHoldTimeThreshold,
            TimeSpan criticalLeakHoldTimeThreshold)
        {
            Guard.ThrowIfNull(manager, nameof(manager));

            registeredManagers[manager.ManagerId] = new RegisteredManager
            {
                Manager = manager,
                ProviderTag = new KeyValuePair<string, object>("provider", provider ?? "unknown"),

                // 仪表测量的实例维度：同 provider 多管理器（如读写分离双工厂）时区分测量，
                // 否则导出层同 label 聚合 last-wins 互相覆盖
                ManagerIdTag = new KeyValuePair<string, object>("manager.id", manager.ManagerId.ToString()),
                ProviderName = provider ?? "unknown",
                PossibleLeakHoldTimeThreshold = possibleLeakHoldTimeThreshold,
                CriticalLeakHoldTimeThreshold = criticalLeakHoldTimeThreshold,
            };
        }

        /// <summary>
        /// 注销连接管理器，由工厂释放管理器前调用。
        /// </summary>
        /// <param name="managerId">连接管理器唯一标识。</param>
        internal static void UnregisterManager(Guid managerId)
        {
            registeredManagers.TryRemove(managerId, out _);
        }

        /// <summary>
        /// 遍历已注册的连接管理器（注册表快照），供指标仪表采集与泄漏快照查询使用。
        /// </summary>
        internal static IEnumerable<RegisteredManager> EnumerateManagers()
        {
            return registeredManagers.Values;
        }

        /// <summary>
        /// 注册的连接管理器及其泄漏判定阈值。
        /// </summary>
        internal sealed class RegisteredManager
        {
            /// <summary>连接管理器。</summary>
            public IInternalDbConnectionManager Manager { get; set; }

            /// <summary>提供程序名称 tag。</summary>
            public KeyValuePair<string, object> ProviderTag { get; set; }

            /// <summary>管理器实例维度 tag（manager.id），同 provider 多管理器时区分仪表测量。</summary>
            public KeyValuePair<string, object> ManagerIdTag { get; set; }

            /// <summary>提供程序名称。</summary>
            public string ProviderName { get; set; }

            /// <summary>可能泄漏的持有时间阈值。</summary>
            public TimeSpan PossibleLeakHoldTimeThreshold { get; set; }

            /// <summary>严重泄漏的持有时间阈值。</summary>
            public TimeSpan CriticalLeakHoldTimeThreshold { get; set; }
        }
    }
}
