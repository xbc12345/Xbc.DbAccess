using System.Collections.Concurrent;
using System.Data.Common;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 非池化连接管理器，每次请求新建连接，归还即物理销毁，不做复用。
    /// </summary>
    internal sealed class DefaultDbConnectionManager : DbConnectionManagerBase
    {
        // 活动连接字典，键为 ConnectionId，值为 DefaultDbConnection
        private readonly ConcurrentDictionary<Guid, DefaultDbConnection> activeConnections
            = new ConcurrentDictionary<Guid, DefaultDbConnection>();
        private readonly Statistics statistics;

        /// <summary>
        /// 初始化非池化连接管理器。
        /// </summary>
        public DefaultDbConnectionManager(DbConnectionOptions connectionOptions, DbProviderFactory providerFactory, IDbConnectionTracker connectionTracker)
            : base(connectionOptions, providerFactory, connectionTracker)
        {
            statistics = new Statistics(connectionOptions.EnableStatistics);
        }

        /// <inheritdoc />
        public override async Task<DbConnection> GetOrCreateAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            statistics.RecordRequest();

            var startTimestamp = StopwatchClock.ElapsedTicks;
            DefaultDbConnection connection;

            try
            {
                connection = await CreateAndOpenConnectionAsync(cancellationToken).ConfigureAwait(false) as DefaultDbConnection;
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

            activeConnections.TryAdd(connection.ConnectionId, connection);
            statistics.RecordCreated();
            connectionTracker.StartTracking(connection.ConnectionId, ManagerId, StopwatchClock.GetDurationFrom(startTimestamp).TotalMilliseconds);
            return connection;
        }

        /// <inheritdoc />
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
        /// 连接生命周期结束事件处理，从活动连接字典中移除并结束追踪、递增释放计数。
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

        /// <inheritdoc />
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

            // 已从活动连接字典中移除（如生命周期结束事件已处理的重复释放），幂等忽略
            if (!activeConnections.ContainsKey(wrapper.ConnectionId))
                return;

            // 释放触发生命周期结束事件完成归还记账
            wrapper.Dispose();
        }

        /// <inheritdoc />
        public override IDbConnectionStatistics GetStatistics()
        {
            ThrowIfDisposed();
            return statistics.GetSnapshot(activeConnections.Count);
        }

        /// <summary>
        /// 释放资源。
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // 使用中释放属调用方误用（.NET 惯例为未定义行为），入口守卫已拒绝新请求，此处仅做单次排空
                foreach (var connection in activeConnections.Values)
                {
                    DestroyConnection(connection);
                }
            }
        }

        /// <summary>
        /// 物理销毁指定的连接（退订事件、结束追踪）。仅在管理器已释放后调用，销毁不涉及名额归还。
        /// </summary>
        private void DestroyConnection(DefaultDbConnection connection)
        {
            // 退订事件后改走显式收尾：EndTracking 不再由事件处理代劳，销毁异常由 DisposeInternal 兜底不影响排空循环
            connection.LifecycleEnded -= Connection_LifecycleEnded;
            connectionTracker.EndTracking(connection.ConnectionId);
            connection.Dispose();
        }

        /// <summary>
        /// 连接统计信息。
        /// </summary>
        private class Statistics
        {
            private readonly bool isEnabled;

            public Statistics(bool isEnabled)
            {
                this.isEnabled = isEnabled;
            }

            private long totalRequests;
            private long totalCreated;
            private long totalCreateFailed;
            private long totalCancelled;
            private long totalReleased;

            public void RecordRequest()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalRequests);
            }

            public void RecordCreated()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalCreated);
            }

            public void RecordCreateFailed()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalCreateFailed);
            }

            public void RecordCancelled()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalCancelled);
            }

            public void RecordReleased()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalReleased);
            }

            /// <summary>
            /// 获取统计信息快照。
            /// </summary>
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
