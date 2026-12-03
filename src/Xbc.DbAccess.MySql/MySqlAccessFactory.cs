namespace Xbc.DbAccess.MySql
{
    /// <summary>
    /// MySQL 数据库访问工厂。
    /// <para>以 MySQL 数据库方言组件集装配数据库访问实例，经 MySqlConnector 驱动提供连接与命令，
    /// SQL 生成、参数绑定、自增 ID 取回与批量插入均按 MySQL 语义执行。</para>
    /// </summary>
    public sealed class MySqlAccessFactory : DbAccessFactoryBase
    {
        /// <summary>
        /// MySQL 数据库方言组件集。
        /// </summary>
        public override DbAccessProviderFactory ProviderFactory => MySqlAccessProviderFactory.Instance;

        /// <summary>
        /// 初始化 MySQL 数据库访问工厂。
        /// </summary>
        /// <param name="connectionOptions">连接选项。</param>
        public MySqlAccessFactory(DbConnectionOptions connectionOptions) : base(connectionOptions)
        {
        }

        /// <summary>
        /// 创建 MySQL 数据库访问工厂。
        /// </summary>
        /// <param name="connectionString">连接字符串。</param>
        public static IDbAccessFactory CreateMySqlFactory(string connectionString)
        {
            Guard.ThrowIfNullOrWhiteSpace(connectionString, nameof(connectionString));

            var connectionOptions = new DbConnectionOptions() { ConnectionString = connectionString, };
            return new MySqlAccessFactory(connectionOptions);
        }

        /// <summary>
        /// 创建 MySQL 数据库访问工厂。
        /// </summary>
        /// <param name="configure">连接选项配置委托。</param>
        public static IDbAccessFactory CreateMySqlFactory(Action<DbConnectionOptions> configure)
        {
            Guard.ThrowIfNull(configure, nameof(configure));

            var connectionOptions = new DbConnectionOptions();
            configure(connectionOptions);

            return new MySqlAccessFactory(connectionOptions);
        }
    }
}
