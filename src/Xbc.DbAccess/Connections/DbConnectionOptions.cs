namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接选项。
    /// </summary>
    public sealed class DbConnectionOptions
    {
        /// <summary>
        /// 连接字符串。
        /// </summary>
        public string ConnectionString { get; set; }

        /// <summary>
        /// 是否启用连接统计功能，默认值为 false。
        /// </summary>
        public bool EnableStatistics { get; set; }

        /// <summary>
        /// 是否启用连接追踪（内存中记录连接状态转换，供泄漏检测查询），默认值为 false。
        /// </summary>
        public bool EnableConnectionTracking { get; set; }

        /// <summary>
        /// 开启后记录借出连接时的调用方堆栈，供泄漏定位（有性能开销）；仅在 <see cref="EnableConnectionTracking"/> 启用时生效。
        /// </summary>
        public bool RecordStackTrace { get; set; }

        /// <summary>
        /// 连接池选项。
        /// <para>此选项为框架内建的进程内连接池（借用/归还，归还时连接保持打开），与 ADO.NET 提供程序的原生连接池（连接串 Pooling 开关）是相互独立的两层。</para>
        /// <para>注意：内建池归还连接时保持打开、从不触发提供程序池的归还动作，原生池会被架空且其容量上限会钳制内建池的打开数（超出即打开超时），应二选一。</para>
        /// </summary>
        public DbConnectionPoolOptions PoolOptions { get; set; } = new DbConnectionPoolOptions();

        /// <summary>
        /// 校验配置约束，非法配置抛出异常。
        /// </summary>
        public void Validate()
        {
            if (string.IsNullOrEmpty(ConnectionString))
                throw new ArgumentNullException(nameof(ConnectionString), "连接字符串不能为空。");

            // 池子选项仅启用时校验，未启用时非法配置不阻断工厂创建
            if (PoolOptions?.Enabled == true)
                PoolOptions.Validate();
        }
    }
}
