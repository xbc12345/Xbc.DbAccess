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
        /// 连接最大寿命，超过该寿命的连接在回收时销毁换新、激活与定时清理时淘汰，默认值为 30 分钟。
        /// <para>防止 NAT、负载均衡器或数据库侧静默断链产生的僵尸连接流入借用者，一直被借用的长寿命连接也会在归还池时被换新。</para>
        /// <para><see cref="TimeSpan.Zero"/> 表示不限制寿命，清理超龄连接时不受 <see cref="MinPoolSize"/> 下限保护，寿命上限优先。</para>
        /// </summary>
        public TimeSpan MaxLifetime { get; set; } = TimeSpan.FromMinutes(30);

        /// <summary>
        /// 是否在连接归还时执行会话状态重置，默认开启。
        /// <para>归还时清理临时表、SET 选项等会话残留，防止上一个借用者的会话状态影响下一个借用者。</para>
        /// <para>注意：重置是否生效取决于方言是否提供重置命令，重置在归还线程同步执行，失败视同连接失效销毁换新；对归还延迟敏感且确认无会话残留风险的应用可关闭。</para>
        /// </summary>
        public bool EnableSessionStateReset { get; set; } = true;

        /// <summary>
        /// 清理间隔时间，默认值为 5 分钟。
        /// </summary>
        public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>
        /// 连接等待超时时间，在超时时间内没有获取到连接时会抛出异常，默认值为 3 秒。
        /// </summary>
        public TimeSpan ConnectionWaitTimeout { get; set; } = TimeSpan.FromSeconds(3);

        /// <summary>
        /// 激活连接时跳过健康检查的时间间隔，默认值为 10 秒。
        /// <para>连接已打开且最近使用时间在此间隔内时跳过连通性验证直接复用；间隔越长复用性能越好但断线检测越滞后，<see cref="TimeSpan.Zero"/> 表示每次激活都验证。</para>
        /// </summary>
        public TimeSpan ValidationSkipInterval { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>
        /// 池内维护命令的超时时间（秒），覆盖激活时的健康检查命令与连接归还时的会话状态重置命令，默认值为 3 秒，0 表示不限时。
        /// </summary>
        public int MaintenanceCommandTimeout { get; set; } = 3;

        /// <summary>
        /// 校验数值约束，非法配置抛出 <see cref="ArgumentOutOfRangeException"/>。
        /// <para>由池化管理器构造时调用；不在属性 setter 中校验，因跨字段约束在逐属性赋值时存在中间非法态。</para>
        /// </summary>
        public void Validate()
        {
            if (MinPoolSize < 0)
                throw new ArgumentOutOfRangeException(nameof(MinPoolSize), MinPoolSize, "连接池最小连接数不能为负数。");

            if (MaxPoolSize < 1)
                throw new ArgumentOutOfRangeException(nameof(MaxPoolSize), MaxPoolSize, "连接池最大连接数至少为 1。");

            if (MinPoolSize > MaxPoolSize)
                throw new ArgumentOutOfRangeException(nameof(MinPoolSize), MinPoolSize, $"连接池最小连接数 {MinPoolSize} 不能大于最大连接数 {MaxPoolSize}。");

            if (MaxIdleTime <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(MaxIdleTime), MaxIdleTime, "连接最大空闲时间不能小于等于 TimeSpan.Zero。");

            if (MaxLifetime < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(MaxLifetime), MaxLifetime, "连接最大寿命不能为负数（TimeSpan.Zero 表示不限制）。");

            if (CleanupInterval <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(CleanupInterval), CleanupInterval, "连接池清理间隔不能小于等于 TimeSpan.Zero。");

            if (ConnectionWaitTimeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(ConnectionWaitTimeout), ConnectionWaitTimeout, "连接等待超时时间不能小于等于 TimeSpan.Zero。");

            if (ValidationSkipInterval < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(ValidationSkipInterval), ValidationSkipInterval, "跳过健康检查的时间间隔不能为负数（TimeSpan.Zero 表示每次激活都验证）。");

            if (MaintenanceCommandTimeout < 0)
                throw new ArgumentOutOfRangeException(nameof(MaintenanceCommandTimeout), MaintenanceCommandTimeout, "池内维护命令超时时间（秒）不能为负数（0 表示不限时）。");
        }
    }
}
