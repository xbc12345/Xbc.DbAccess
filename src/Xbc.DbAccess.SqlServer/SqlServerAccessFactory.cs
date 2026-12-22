namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 数据库访问工厂。
    /// <para>NETFRAMEWORK 目标经 System.Data.SqlClient 提供连接与命令，其余目标经 Microsoft.Data.SqlClient。</para>
    /// </summary>
    public sealed class SqlServerAccessFactory : DbAccessFactoryBase
    {
        /// <inheritdoc />
        public override DbAccessProviderFactory ProviderFactory => SqlServerAccessProviderFactory.Instance;

        /// <summary>
        /// 初始化 SQL Server 数据库访问工厂。
        /// </summary>
        public SqlServerAccessFactory(DbConnectionOptions connectionOptions) : base(connectionOptions)
        {
        }

        /// <summary>
        /// 创建 SQL Server 数据库访问工厂。
        /// </summary>
        public static IDbAccessFactory CreateSqlServerFactory(string connectionString)
        {
            Guard.ThrowIfNullOrWhiteSpace(connectionString, nameof(connectionString));

            var connectionOptions = new DbConnectionOptions() { ConnectionString = connectionString };
            return new SqlServerAccessFactory(connectionOptions);
        }

        /// <summary>
        /// 创建 SQL Server 数据库访问工厂。
        /// </summary>
        public static IDbAccessFactory CreateSqlServerFactory(Action<DbConnectionOptions> configure)
        {
            Guard.ThrowIfNull(configure, nameof(configure));

            var connectionOptions = new DbConnectionOptions();
            configure(connectionOptions);
            return new SqlServerAccessFactory(connectionOptions);
        }
    }
}
