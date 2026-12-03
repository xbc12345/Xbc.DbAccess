namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL 数据库访问工厂。
    /// <para>以 PostgreSQL 数据库方言组件集装配数据库访问实例，经 Npgsql 驱动提供连接与命令，
    /// SQL 生成、参数绑定、自增 ID 取回与批量插入均按 PostgreSQL 语义执行。</para>
    /// </summary>
    public sealed class NpgsqlAccessFactory : DbAccessFactoryBase
    {
        /// <summary>
        /// PostgreSQL 数据库方言组件集。
        /// </summary>
        public override DbAccessProviderFactory ProviderFactory => NpgsqlAccessProviderFactory.Instance;

        /// <summary>
        /// 初始化 PostgreSQL 数据库访问工厂。
        /// </summary>
        /// <param name="connectionOptions">连接选项。</param>
        public NpgsqlAccessFactory(DbConnectionOptions connectionOptions) : base(connectionOptions)
        {
        }

        /// <summary>
        /// 创建 PostgreSQL 数据库访问工厂。
        /// </summary>
        /// <param name="connectionString">连接字符串。</param>
        public static IDbAccessFactory CreateNpgsqlFactory(string connectionString)
        {
            Guard.ThrowIfNullOrWhiteSpace(connectionString, nameof(connectionString));

            var connectionOptions = new DbConnectionOptions() { ConnectionString = connectionString, };
            return new NpgsqlAccessFactory(connectionOptions);
        }

        /// <summary>
        /// 创建 PostgreSQL 数据库访问工厂。
        /// </summary>
        /// <param name="configure">连接选项配置委托。</param>
        public static IDbAccessFactory CreateNpgsqlFactory(Action<DbConnectionOptions> configure)
        {
            Guard.ThrowIfNull(configure, nameof(configure));

            var connectionOptions = new DbConnectionOptions();
            configure(connectionOptions);

            return new NpgsqlAccessFactory(connectionOptions);
        }
    }
}
