namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// 连接追踪信息，记录单个连接从创建到释放的完整生命周期。
    /// </summary>
    public class DbConnectionTrackingInfo
    {
        private long createdTimestamp;
        private long acquiredTimestamp;
        private long recycledTimestamp;
        private long releasedTimestamp;

        /// <summary>
        /// 连接唯一标识。
        /// </summary>
        public Guid ConnectionId { get; internal set; }

        /// <summary>
        /// 连接管理器唯一标识。
        /// </summary>
        public Guid ManagerId { get; internal set; }

        /// <summary>
        /// 连接创建时间。
        /// </summary>
        public DateTime CreatedAt { get; internal set; }

        /// <summary>
        /// 最近一次借出的时间，首次创建与连接池复用时都会更新。
        /// </summary>
        public DateTime AcquiredAt { get; internal set; }

        /// <summary>
        /// 连接复用次数，非池化连接恒为 0。
        /// </summary>
        public int ReacquireCount { get; internal set; }

        /// <summary>
        /// 最近一次归还入池的时间，非池化连接恒为 null。
        /// </summary>
        public DateTime? RecycledAt { get; internal set; }

        /// <summary>
        /// 连接物理销毁的时间。
        /// </summary>
        public DateTime? ReleasedAt { get; internal set; }

        /// <summary>
        /// 连接当前的追踪状态。
        /// </summary>
        public DbConnectionTrackingState State { get; internal set; }

        /// <summary>
        /// 最近一次借出时的调用方堆栈，未开启堆栈记录时为 null。
        /// </summary>
        public string AcquireStackTrace { get; internal set; }

        /// <summary>
        /// 最近一次执行的 SQL 语句，归还后保留、再次借出时清空。
        /// </summary>
        public string Sql { get; internal set; }

        /// <summary>
        /// 连接创建时的 StopwatchClock 计时值，仅供时长计算，不对应实际时间点。
        /// </summary>
        internal long CreatedTimestamp
        {
            get => Interlocked.Read(ref createdTimestamp);
            set => Interlocked.Exchange(ref createdTimestamp, value);
        }

        /// <summary>
        /// 最近一次借出时的 StopwatchClock 计时值，仅供时长计算，不对应实际时间点。
        /// </summary>
        internal long AcquiredTimestamp
        {
            get => Interlocked.Read(ref acquiredTimestamp);
            set => Interlocked.Exchange(ref acquiredTimestamp, value);
        }

        /// <summary>
        /// 最近一次归还入池时的 StopwatchClock 计时值，未归还时为 0，仅供时长计算、不对应实际时间点。
        /// </summary>
        internal long RecycledTimestamp
        {
            get => Interlocked.Read(ref recycledTimestamp);
            set => Interlocked.Exchange(ref recycledTimestamp, value);
        }

        /// <summary>
        /// 连接释放时的 StopwatchClock 计时值，未释放时为 0，仅供时长计算、不对应实际时间点。
        /// </summary>
        internal long ReleasedTimestamp
        {
            get => Interlocked.Read(ref releasedTimestamp);
            set => Interlocked.Exchange(ref releasedTimestamp, value);
        }

        /// <summary>
        /// 连接是否正在使用中（已借出或正在执行命令）。
        /// </summary>
        public bool IsInUse => State == DbConnectionTrackingState.Acquired || State == DbConnectionTrackingState.Active;

        /// <summary>
        /// 连接的总生命周期时长，已释放时为创建到释放的时长，未释放时为创建到当前的时长。
        /// </summary>
        public TimeSpan TotalLifetime
        {
            get
            {
                if (ReleasedTimestamp != 0)
                    return StopwatchClock.GetDuration(CreatedTimestamp, ReleasedTimestamp);
                else
                    return StopwatchClock.GetDurationFrom(CreatedTimestamp);
            }
        }

        /// <summary>
        /// 当前持有连接的时长，已释放时为借出到释放的时长，已归还时为借出到归还的时长，使用中时为借出到当前的时长，
        /// 其余状态（正常路径不可达的防御分支）返回 <see cref="TimeSpan.Zero"/>。
        /// </summary>
        public TimeSpan CurrentHoldDuration
        {
            get
            {
                // 所有时长计算基于 StopwatchClock 全局时钟，不受系统时间调整影响，精度统一
                if (State == DbConnectionTrackingState.Released && ReleasedTimestamp != 0)
                    return StopwatchClock.GetDuration(AcquiredTimestamp, ReleasedTimestamp);
                else if (State == DbConnectionTrackingState.Recycled && RecycledTimestamp != 0)
                    return StopwatchClock.GetDuration(AcquiredTimestamp, RecycledTimestamp);
                else if (IsInUse)
                    return StopwatchClock.GetDurationFrom(AcquiredTimestamp);
                else
                    return TimeSpan.Zero;
            }
        }

        /// <summary>
        /// 检查连接是否泄漏（正在使用且持有时长超过指定阈值）。
        /// </summary>
        /// <param name="threshold">泄漏检测阈值。</param>
        public bool IsLeaked(TimeSpan threshold)
        {
            return IsInUse && StopwatchClock.GetDurationFrom(AcquiredTimestamp) > threshold;
        }
    }
}
