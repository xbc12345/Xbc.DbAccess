namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接池选项。
    /// </summary>
    public sealed class DbConnectionPoolOptions
    {
        /// <summary>
        /// 是否启用连接池，默认值为 false。
        /// </summary>
        public bool Enabled { get; set; }

        /// <summary>
        /// 最小连接数，首次获取连接时懒预热创建指定数量的连接（不阻塞构造函数），也是清理连接时的下限，默认值为 5。
        /// </summary>
        public int MinPoolSize { get; set; } = 5;

        /// <summary>
        /// 最大连接数，默认值为 100。
        /// </summary>
        public int MaxPoolSize { get; set; } = 100;

        /// <summary>
        /// 连接最大空闲时间，超过该时间的连接可能会被清理，默认值为 15 分钟。
        /// </summary>
        public TimeSpan MaxIdleTime { get; set; } = TimeSpan.FromMinutes(15);

        /// <summary>
        /// 连接最大寿命，超龄连接在归还入池、取用激活与定时清理时被淘汰销毁，默认值为 30 分钟，<see cref="TimeSpan.Zero"/> 表示不限制寿命。
        /// <para>防止 NAT、负载均衡器或数据库侧静默断链产生的僵尸连接流入借用者，一直被借用的长寿命连接也会在归还池时被淘汰。</para>
        /// </summary>
        public TimeSpan MaxLifetime { get; set; } = TimeSpan.FromMinutes(30);

        /// <summary>
        /// 是否在连接归还时执行会话状态重置，默认值为 true。
        /// <para>注意：重置是否生效取决于方言是否提供重置命令，重置在归还时同步执行，失败视同连接失效销毁；对归还延迟敏感且确认无会话残留风险的应用可关闭。</para>
        /// </summary>
        public bool EnableSessionStateReset { get; set; } = true;

        /// <summary>
        /// 连接池清理间隔时间，默认值为 5 分钟。
        /// </summary>
        public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>
        /// 连接等待超时时间，在超时时间内没有获取到连接时会抛出 <see cref="PoolingDbConnectionExhaustedException"/> 异常，默认值为 3 秒。
        /// </summary>
        public TimeSpan ConnectionWaitTimeout { get; set; } = TimeSpan.FromSeconds(3);

        /// <summary>
        /// 激活连接时跳过健康检查的时间间隔，默认值为 10 秒。
        /// <para>连接已打开且最近使用时间在此间隔内时跳过连通性验证直接复用；间隔越长复用性能越好但断线检测越滞后。</para>
        /// </summary>
        public TimeSpan ValidationSkipInterval { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>
        /// 连接池内维护命令的超时时间（秒），覆盖激活时的健康检查命令与连接归还时的会话状态重置命令，默认值为 3 秒，0 表示不限时。
        /// </summary>
        public int MaintenanceCommandTimeout { get; set; } = 3;

        /// <summary>
        /// 校验数值约束，非法配置抛出异常。
        /// </summary>
        public void Validate()
        {
            if (MinPoolSize < 0)
                throw new ArgumentOutOfRangeException(nameof(MinPoolSize), MinPoolSize, "连接池最小连接数不能为负数。");

            if (MaxPoolSize < 1)
                throw new ArgumentOutOfRangeException(nameof(MaxPoolSize), MaxPoolSize, "连接池最大连接数不能小于 1。");

            if (MinPoolSize > MaxPoolSize)
                throw new ArgumentOutOfRangeException(nameof(MinPoolSize), MinPoolSize, "连接池最小连接数不能大于最大连接数。");

            if (MaxIdleTime <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(MaxIdleTime), MaxIdleTime, "连接最大空闲时间不能小于或等于 TimeSpan.Zero。");

            if (MaxLifetime < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(MaxLifetime), MaxLifetime, "连接最大寿命不能小于 TimeSpan.Zero。");

            if (CleanupInterval <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(CleanupInterval), CleanupInterval, "连接池清理间隔不能小于或等于 TimeSpan.Zero。");

            if (ConnectionWaitTimeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(ConnectionWaitTimeout), ConnectionWaitTimeout, "连接等待超时时间不能小于或等于 TimeSpan.Zero。");

            if (ValidationSkipInterval <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(ValidationSkipInterval), ValidationSkipInterval, "跳过健康检查的时间间隔不能小于或等于 TimeSpan.Zero。");

            if (MaintenanceCommandTimeout < 0)
                throw new ArgumentOutOfRangeException(nameof(MaintenanceCommandTimeout), MaintenanceCommandTimeout, "连接池内维护命令超时时间不能小于 0。");
        }
    }
}
