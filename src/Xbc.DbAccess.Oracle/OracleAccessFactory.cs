namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle 数据库访问工厂。
    /// <para>以 Oracle 数据库方言组件集装配数据库访问实例，经 ODP.NET 驱动提供连接与命令（参数按名称绑定），
    /// SQL 生成、自增 ID 取回与批量插入均按 Oracle 语义执行。</para>
    /// </summary>
    public sealed class OracleAccessFactory : DbAccessFactoryBase
    {
        /// <summary>
        /// Oracle 数据库方言组件集。
        /// </summary>
        public override DbAccessProviderFactory ProviderFactory => OracleAccessProviderFactory.Instance;

        /// <summary>
        /// 初始化 Oracle 数据库访问工厂。
        /// </summary>
        /// <param name="connectionOptions">连接选项。</param>
        public OracleAccessFactory(DbConnectionOptions connectionOptions) : base(connectionOptions)
        {
        }

        /// <summary>
        /// 创建 Oracle 数据库访问工厂。
        /// </summary>
        /// <param name="connectionString">连接字符串。</param>
        public static IDbAccessFactory CreateOracleFactory(string connectionString)
        {
            Guard.ThrowIfNullOrWhiteSpace(connectionString, nameof(connectionString));

            var connectionOptions = new DbConnectionOptions() { ConnectionString = connectionString };
            return new OracleAccessFactory(connectionOptions);
        }

        /// <summary>
        /// 创建 Oracle 数据库访问工厂。
        /// </summary>
        /// <param name="configure">连接选项配置委托。</param>
        public static IDbAccessFactory CreateOracleFactory(Action<DbConnectionOptions> configure)
        {
            Guard.ThrowIfNull(configure, nameof(configure));

            var connectionOptions = new DbConnectionOptions();
            configure(connectionOptions);

            return new OracleAccessFactory(connectionOptions);
        }
    }
}
