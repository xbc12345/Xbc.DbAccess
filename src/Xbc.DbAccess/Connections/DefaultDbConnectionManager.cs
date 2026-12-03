using System.Collections.Concurrent;
using System.Data.Common;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 默认连接管理器。
    /// <para>每次请求都需要新建连接，使用完毕后直接释放。</para>
    /// </summary>
    internal sealed class DefaultDbConnectionManager : DbConnectionManagerBase
    {
        // 活动连接字典，键为 ConnectionId，值为 DefaultDbConnection
        private readonly ConcurrentDictionary<Guid, DefaultDbConnection> activeConnections
            = new ConcurrentDictionary<Guid, DefaultDbConnection>();
        private readonly Statistics statistics;

        /// <summary>
        /// 初始化默认连接管理器。
        /// </summary>
        /// <param name="connectionOptions">连接选项。</param>
        /// <param name="providerFactory">提供程序工厂。</param>
        /// <param name="connectionTracker">连接追踪器。</param>
        public DefaultDbConnectionManager(DbConnectionOptions connectionOptions, DbProviderFactory providerFactory, IDbConnectionTracker connectionTracker)
            : base(connectionOptions, providerFactory, connectionTracker)
        {
            statistics = new Statistics(connectionOptions.EnableStatistics);
        }

        /// <summary>
        /// 获取或创建连接，每次请求新建（非池化不复用），创建失败计入 CreateFailed 后原样抛出。
        /// </summary>
        /// <param name="cancellationToken">取消令牌。</param>
        public override async Task<DbConnection> GetOrCreateAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            statistics.RecordRequest();

            // 与 Diagnostics 组件共享同一时钟源，追踪耗时方式一致
            var startTimestamp = StopwatchClock.ElapsedTicks;
            DefaultDbConnection newConnection;

            try
            {
                newConnection = await CreateActiveConnectionAsync(cancellationToken).ConfigureAwait(false) as DefaultDbConnection;
            }
            catch (OperationCanceledException)
            {
                statistics.RecordCancelled();
                throw;
            }
            catch
            {
                statistics.RecordCreateFailed();
                throw;
            }

            // 登记与记账环节不进 catch，吞掉异常会在 Created 与 CreateFailed 各计一次，破坏互斥恒等式
            activeConnections.TryAdd(newConnection.ConnectionId, newConnection);
            statistics.RecordCreated();

            connectionTracker.StartTracking(newConnection.ConnectionId, ManagerId, StopwatchClock.GetDurationFrom(startTimestamp).TotalMilliseconds);
            return newConnection;
        }

        /// <summary>
        /// 创建 <see cref="DefaultDbConnection"/> 包装器实例。
        /// </summary>
        protected override DbConnectionWrapper CreateDbConnectionWrapper()
        {
            var innerConnection = providerFactory.CreateConnection();
            var defaultConnection = new DefaultDbConnection(innerConnection)
            {
                ConnectionString = connectionOptions.ConnectionString
            };

            defaultConnection.LifecycleEnded += Connection_LifecycleEnded;
            return defaultConnection;
        }

        /// <summary>
        /// 连接生命周期结束事件处理，从活动集合移除并结束追踪、递增释放计数（两者成对发生，保证统计恒等式）。
        /// </summary>
        private void Connection_LifecycleEnded(object sender, Guid connectionId)
        {
            if (sender is not DefaultDbConnection)
                return;

            // 管理器已释放时跳过，Dispose 流程会统一清理各连接，迟到的释放事件无需处理
            if (IsDisposed)
                return;

            if (activeConnections.TryRemove(connectionId, out _))
            {
                connectionTracker.EndTracking(connectionId);
                statistics.RecordReleased();
            }
        }

        /// <summary>
        /// 释放指定的连接。
        /// </summary>
        /// <param name="connection">要释放的连接。</param>
        public override void Release(DbConnection connection)
        {
            if (connection == null)
                return;

            if (IsDisposed)
                return;

            // 只释放由本管理器创建的连接，防止误传的外部连接被强制释放
            if (connection is not DefaultDbConnection wrapper)
            {
                DbAccessDiagnosticLog.Warn(nameof(DefaultDbConnectionManager), "释放的连接不是当前连接管理器创建的连接，已忽略：{ConnectionType}。", connection.GetType().ToString());
                return;
            }

            // 已从活动集合中移除（如生命周期结束事件已处理的重复释放），幂等忽略
            if (!activeConnections.ContainsKey(wrapper.ConnectionId))
                return;

            // 释放触发生命周期结束事件完成归还记账，关闭与释放异常由连接包装器内部处理（DisposeInternal），不向调用方传播
            connection.Dispose();
        }

        /// <summary>
        /// 获取当前连接管理器的统计信息。
        /// </summary>
        public override IDbConnectionStatistics GetStatistics()
        {
            ThrowIfDisposed();
            return statistics.GetSnapshot(activeConnections.Count);
        }

        /// <summary>
        /// 释放资源。
        /// </summary>
        /// <param name="disposing">是否释放托管资源。</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // 使用中释放属调用方误用（.NET 惯例为未定义行为），入口守卫已拒绝新请求，此处仅做单次排空
                foreach (var connection in activeConnections.Values)
                {
                    DisposeConnection(connection);
                }
            }
        }

        /// <summary>
        /// 释放单个连接，退订事件、结束追踪并关闭释放资源。
        /// </summary>
        /// <param name="connection">要释放的连接。</param>
        private void DisposeConnection(DefaultDbConnection connection)
        {
            // 取消订阅事件，避免调用 Dispose 方法时触发事件
            connection.LifecycleEnded -= Connection_LifecycleEnded;

            // 事件已退订，需显式结束追踪，否则追踪记录会永久滞留在追踪器中
            connectionTracker.EndTracking(connection.ConnectionId);

            // 关闭与释放异常由连接包装器内部处理（DisposeInternal），排空循环不因单个连接中断
            connection.Dispose();
        }

        /// <summary>
        /// 统计信息。只维护单调递增的事件累计器，活动数由 GetSnapshot 快照时从活动集合测量传入。
        /// </summary>
        private class Statistics
        {
            private readonly bool isEnabled;

            public Statistics(bool isEnabled)
            {
                this.isEnabled = isEnabled;
            }

            // 通用累计器（单调递增，只计事件）
            private long totalRequests;
            private long totalCreated;
            private long totalCreateFailed;
            private long totalCancelled;
            private long totalReleased;

            /// <summary>
            /// 记录连接请求。
            /// </summary>
            public void RecordRequest()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalRequests);
            }

            /// <summary>
            /// 记录连接创建成功。
            /// </summary>
            public void RecordCreated()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalCreated);
            }

            /// <summary>
            /// 记录连接创建失败（不含借用者取消）。
            /// </summary>
            public void RecordCreateFailed()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalCreateFailed);
            }

            /// <summary>
            /// 记录借用者取消（创建/打开阶段的令牌取消）。
            /// </summary>
            public void RecordCancelled()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalCancelled);
            }

            /// <summary>
            /// 记录连接释放。
            /// </summary>
            public void RecordReleased()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalReleased);
            }

            /// <summary>
            /// 获取统计信息快照。
            /// </summary>
            /// <param name="activeCount">活动集合实时计数（调用方测量传入）。</param>
            public IDbConnectionStatistics GetSnapshot(int activeCount)
            {
                if (!isEnabled)
                    return null;

                return new DefaultDbConnectionStatistics
                {
                    TotalRequests = Interlocked.Read(ref totalRequests),
                    TotalCreated = Interlocked.Read(ref totalCreated),
                    TotalCreateFailed = Interlocked.Read(ref totalCreateFailed),
                    TotalCancelled = Interlocked.Read(ref totalCancelled),
                    TotalReleased = Interlocked.Read(ref totalReleased),
                    ActiveConnections = activeCount,
                };
            }
        }
    }
}
