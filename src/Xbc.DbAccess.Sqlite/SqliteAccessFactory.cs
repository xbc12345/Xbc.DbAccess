namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite 数据库访问工厂。
    /// <para>以 SQLite 数据库方言组件集装配数据库访问实例，经 System.Data.SQLite 驱动提供连接与命令；
    /// 方言不支持架构与 bulk 插入组件，批量插入按事务内逐条策略执行。</para>
    /// </summary>
    public sealed class SqliteAccessFactory : DbAccessFactoryBase
    {
        /// <summary>
        /// SQLite 数据库方言组件集。
        /// </summary>
        public override DbAccessProviderFactory ProviderFactory => SqliteAccessProviderFactory.Instance;

        /// <summary>
        /// 初始化 SQLite 数据库访问工厂。
        /// </summary>
        /// <param name="connectionOptions">连接选项。</param>
        public SqliteAccessFactory(DbConnectionOptions connectionOptions) : base(connectionOptions)
        {
        }

        /// <summary>
        /// 创建 SQLite 数据库访问工厂。
        /// </summary>
        /// <param name="connectionString">连接字符串。</param>
        public static IDbAccessFactory CreateSqliteFactory(string connectionString)
        {
            Guard.ThrowIfNullOrWhiteSpace(connectionString, nameof(connectionString));

            var connectionOptions = new DbConnectionOptions { ConnectionString = connectionString };
            return new SqliteAccessFactory(connectionOptions);
        }

        /// <summary>
        /// 创建 SQLite 数据库访问工厂。
        /// </summary>
        /// <param name="configure">连接选项配置委托。</param>
        public static IDbAccessFactory CreateSqliteFactory(Action<DbConnectionOptions> configure)
        {
            Guard.ThrowIfNull(configure, nameof(configure));

            var connectionOptions = new DbConnectionOptions();
            configure(connectionOptions);

            return new SqliteAccessFactory(connectionOptions);
        }
    }
}
