using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// 启用连接追踪时使用的实现，在内存字典中记录连接状态转换，供泄漏检测查询。
    /// </summary>
    internal sealed class DefaultDbConnectionTracker : IDbConnectionTracker
    {
        private readonly DbConnectionTrackingOptions trackingOptions;

        // 追踪连接字典：ConnectionId -> ConnectionInfo
        private readonly ConcurrentDictionary<Guid, DbConnectionTrackingInfo> trackedConnections
            = new ConcurrentDictionary<Guid, DbConnectionTrackingInfo>();

        public DefaultDbConnectionTracker(DbConnectionTrackingOptions trackingOptions)
        {
            this.trackingOptions = trackingOptions;
        }

        /// <inheritdoc />
        public void StartTracking(Guid connectionId, Guid managerId)
        {
            var info = new DbConnectionTrackingInfo
            {
                ConnectionId = connectionId,
                ManagerId = managerId,
                CreatedAt = DateTime.Now,
                CreatedTimestamp = StopwatchClock.ElapsedTicks,
                AcquiredAt = DateTime.Now,
                AcquiredTimestamp = StopwatchClock.ElapsedTicks,
                State = DbConnectionTrackingState.Acquired,
                AcquireStackTrace = trackingOptions.RecordStackTrace ? GetStackTrace() : null
            };

            if (!trackedConnections.TryAdd(connectionId, info))
                DbAccessDiagnosticLog.Warn(nameof(DefaultDbConnectionTracker), "连接已被追踪，忽略重复的追踪请求，连接ID: {ConnectionId}。", connectionId);
        }

        /// <inheritdoc />
        public void MarkActive(Guid connectionId, string sql = null)
        {
            if (trackedConnections.TryGetValue(connectionId, out var info))
            {
                info.State = DbConnectionTrackingState.Active;
                info.Sql = sql;
            }
            else
            {
                DbAccessDiagnosticLog.Warn(nameof(DefaultDbConnectionTracker), "尝试标记不存在的连接为 '{State}' 状态，连接ID: {ConnectionId}。", DbConnectionTrackingState.Active, connectionId);
            }
        }

        /// <inheritdoc />
        public void MarkRecycled(Guid connectionId)
        {
            if (trackedConnections.TryGetValue(connectionId, out var info))
            {
                info.State = DbConnectionTrackingState.Recycled;
                info.RecycledAt = DateTime.Now;
                info.RecycledTimestamp = StopwatchClock.ElapsedTicks;
            }
            else
            {
                DbAccessDiagnosticLog.Warn(nameof(DefaultDbConnectionTracker), "尝试标记不存在的连接为 '{State}' 状态，连接ID: {ConnectionId}。", DbConnectionTrackingState.Recycled, connectionId);
            }
        }

        /// <inheritdoc />
        public void MarkReacquired(Guid connectionId)
        {
            if (trackedConnections.TryGetValue(connectionId, out var info))
            {
                info.State = DbConnectionTrackingState.Acquired;
                info.AcquiredAt = DateTime.Now;
                info.AcquiredTimestamp = StopwatchClock.ElapsedTicks;
                info.ReacquireCount++;

                // 借出堆栈刷新为最近一次从池中取出的调用点（泄漏定位依据），否则停留在首次创建路径；未开启堆栈记录时置 null 防残留
                info.AcquireStackTrace = trackingOptions.RecordStackTrace ? GetStackTrace() : null;

                // 新借用者尚未执行 SQL，清空上一借用者的残留语句，避免追踪快照误导排查
                info.Sql = null;
            }
            else
            {
                DbAccessDiagnosticLog.Warn(nameof(DefaultDbConnectionTracker), "尝试标记不存在的连接为 '{State}' 状态，连接ID: {ConnectionId}。", DbConnectionTrackingState.Acquired, connectionId);
            }
        }

        /// <inheritdoc />
        public void EndTracking(Guid connectionId)
        {
            if (trackedConnections.TryGetValue(connectionId, out var info))
            {
                info.State = DbConnectionTrackingState.Released;
                info.ReleasedAt = DateTime.Now;
                info.ReleasedTimestamp = StopwatchClock.ElapsedTicks;

                trackedConnections.TryRemove(connectionId, out _);
            }
            else
            {
                DbAccessDiagnosticLog.Warn(nameof(DefaultDbConnectionTracker), "尝试标记不存在的连接为 '{State}' 状态，连接ID: {ConnectionId}。", DbConnectionTrackingState.Released, connectionId);
            }
        }

        /// <summary>
        /// 采集调用方堆栈文本，跳过库自身帧，供泄漏定位与调用点排查。
        /// </summary>
        private string GetStackTrace(int maxFrames = 10)
        {
            try
            {
                var frames = new StackTrace(true).GetFrames();
                if (frames == null)
                    return null;

                var sb = new StringBuilder();
                var recorded = 0;

                foreach (var frame in frames)
                {
                    // 借出路径的库内帧对泄漏定位是噪音，按定义程序集过滤，首帧即借用者代码
                    if (frame.GetMethod()?.DeclaringType?.Assembly == typeof(DefaultDbConnectionTracker).Assembly)
                        continue;

                    sb.AppendLine(frame.ToString());
                    if (++recorded >= maxFrames)
                        break;
                }

                return recorded == 0 ? null : sb.ToString();
            }
            catch
            {
                return null;
            }
        }

        /// <inheritdoc />
        public IReadOnlyList<DbConnectionTrackingInfo> FindAll(Predicate<DbConnectionTrackingInfo> predicate = null)
        {
            if (predicate == null)
                return trackedConnections.Values.OrderBy(x => x.CreatedTimestamp).ToList();

            return trackedConnections.Values
                .Where(x => predicate(x))
                .OrderBy(x => x.CreatedTimestamp)
                .ToList();
        }
    }
}
