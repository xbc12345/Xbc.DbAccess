namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// 连接追踪信息，记录单个连接从创建到释放的完整生命周期。
    /// <para>状态字段无锁同步，追踪器写入、查询方（FindAll / 指标采集）并发读取，
    /// 观察者最坏读到滞后一帧的状态；泄漏判定与指标统计容忍该抖动，不加锁以避免热路径开销。</para>
    /// </summary>
    public class DbConnectionTrackingInfo
    {
        // 时间戳/耗时字段由追踪器线程写入、观察者线程（FindAll / 泄漏判定 / 快照查询）并发读取，
        // 32 位平台上 8 字节赋值被拆成两条 4 字节写指令，撕裂读会扭曲持有时长进而误判泄漏，
        // 故一律经 Interlocked 原子读写；两个可空时间戳以 0 作未设置哨兵（Stopwatch 时钟自进程启动递增，正常取值恒为正）
        private long createdTimestamp;
        private double acquireDurationMs;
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
        /// 连接创建时的高精度时间戳，仅供 <see cref="TotalLifetime"/> 计算时长使用，不对应实际时间点。
        /// </summary>
        internal long CreatedTimestamp
        {
            get => Interlocked.Read(ref createdTimestamp);
            set => Interlocked.Exchange(ref createdTimestamp, value);
        }

        /// <summary>
        /// 最近一次获取连接的时间（首次创建或连接池复用时更新）。
        /// </summary>
        public DateTime AcquiredAt { get; internal set; }

        /// <summary>
        /// 最近一次获取连接时的高精度时间戳，仅供 <see cref="CurrentHoldDuration"/> 和 <see cref="ActiveHoldDuration"/> 计算时长使用，不对应实际时间点。
        /// </summary>
        internal long AcquiredTimestamp
        {
            get => Interlocked.Read(ref acquiredTimestamp);
            set => Interlocked.Exchange(ref acquiredTimestamp, value);
        }

        /// <summary>
        /// 最近一次获取连接的耗时（毫秒）；连接池模式下含等待空闲连接与创建新连接的时间。
        /// </summary>
        public double AcquireDurationMs
        {
            // CompareExchange(ref x, 0, 0)：原值恒写回同值，仅借原子性读取
            get => Interlocked.CompareExchange(ref acquireDurationMs, 0d, 0d);
            set => Interlocked.Exchange(ref acquireDurationMs, value);
        }

        /// <summary>
        /// 连接复用次数（仅连接池模式下有意义，表示连接被重新获取的次数）。
        /// </summary>
        public int ReacquireCount { get; internal set; }

        /// <summary>
        /// 最近一次回收时间（仅连接池模式，连接被归还到池中的时间）。
        /// </summary>
        public DateTime? RecycledAt { get; internal set; }

        /// <summary>
        /// 最近一次回收时的高精度时间戳，仅供 <see cref="CurrentHoldDuration"/> 计算时长使用，不对应实际时间点。
        /// </summary>
        internal long? RecycledTimestamp
        {
            get
            {
                var value = Interlocked.Read(ref recycledTimestamp);
                return value == 0 ? (long?)null : value;
            }
            set => Interlocked.Exchange(ref recycledTimestamp, value ?? 0);
        }

        /// <summary>
        /// 连接释放时间（连接被彻底关闭，不再归还连接池）。
        /// </summary>
        public DateTime? ReleasedAt { get; internal set; }

        /// <summary>
        /// 连接释放时的高精度时间戳，仅供 <see cref="TotalLifetime"/> 和 <see cref="CurrentHoldDuration"/> 计算时长使用，不对应实际时间点。
        /// </summary>
        internal long? ReleasedTimestamp
        {
            get
            {
                var value = Interlocked.Read(ref releasedTimestamp);
                return value == 0 ? (long?)null : value;
            }
            set => Interlocked.Exchange(ref releasedTimestamp, value ?? 0);
        }

        /// <summary>
        /// 连接当前追踪状态。
        /// </summary>
        public DbConnectionTrackingState State { get; internal set; }

        /// <summary>
        /// 获取连接时的调用堆栈（需开启堆栈记录选项）。
        /// </summary>
        public string AcquireStackTrace { get; internal set; }

        /// <summary>
        /// 回收连接时的调用堆栈（仅连接池模式，需开启堆栈记录选项）。
        /// </summary>
        public string RecycleStackTrace { get; internal set; }

        /// <summary>
        /// 释放连接时的调用堆栈（需开启堆栈记录选项）。
        /// </summary>
        public string ReleaseStackTrace { get; internal set; }

        /// <summary>
        /// 当前正在执行的 SQL 语句。
        /// </summary>
        public string Sql { get; internal set; }

        /// <summary>
        /// 连接是否已释放（不再归还连接池）。
        /// </summary>
        public bool IsReleased => State == DbConnectionTrackingState.Released && ReleasedAt.HasValue;

        /// <summary>
        /// 连接的总生命周期时长，已释放时为连接创建时间到释放时间，否则为连接创建时间到当前。
        /// </summary>
        public TimeSpan TotalLifetime
        {
            get
            {
                if (ReleasedTimestamp.HasValue)
                    return StopwatchClock.GetDuration(CreatedTimestamp, ReleasedTimestamp.Value);
                else
                    return StopwatchClock.GetDurationFrom(CreatedTimestamp);
            }
        }

        /// <summary>
        /// 从最近一次获取到当前的时长（泄漏检测用）；连接不在使用中时返回 <see cref="TimeSpan.Zero"/>。
        /// </summary>
        internal TimeSpan ActiveHoldDuration => IsInUse ? StopwatchClock.GetDurationFrom(AcquiredTimestamp) : TimeSpan.Zero;

        /// <summary>
        /// 当前持有连接的时长。
        /// <para>已释放的连接为最近一次获取到释放的时长。</para>
        /// <para>已回收的连接为最近一次获取到回收的时长。</para>
        /// <para>使用中的连接为最近一次获取到当前的时长。</para>
        /// <para>其余状态（正常路径不可达的防御分支）返回 <see cref="TimeSpan.Zero"/>。</para>
        /// </summary>
        public TimeSpan CurrentHoldDuration
        {
            get
            {
                // 所有时长计算基于 StopwatchClock 全局时钟，不受系统时间调整影响，精度统一
                if (State == DbConnectionTrackingState.Released && ReleasedTimestamp.HasValue)
                    return StopwatchClock.GetDuration(AcquiredTimestamp, ReleasedTimestamp.Value);
                else if (State == DbConnectionTrackingState.Recycled && RecycledTimestamp.HasValue)
                    return StopwatchClock.GetDuration(AcquiredTimestamp, RecycledTimestamp.Value);
                else if (IsInUse)
                    return StopwatchClock.GetDurationFrom(AcquiredTimestamp);
                else
                    return TimeSpan.Zero;
            }
        }

        /// <summary>
        /// 连接是否正在使用中（处于获取或活动状态）。
        /// </summary>
        public bool IsInUse
        {
            get
            {
                return State == DbConnectionTrackingState.Acquired ||
                    State == DbConnectionTrackingState.Active;
            }
        }

        /// <summary>
        /// 检查连接是否泄漏（正在使用且持有时间超过指定阈值）。
        /// </summary>
        /// <param name="threshold">泄漏检测阈值。</param>
        public bool IsLeaked(TimeSpan threshold)
        {
            return IsInUse && ActiveHoldDuration > threshold;
        }
    }
}
