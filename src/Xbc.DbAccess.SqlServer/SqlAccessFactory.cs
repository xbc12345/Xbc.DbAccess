#if NETFRAMEWORK
using System.Data.SqlClient;
#else
using Microsoft.Data.SqlClient;
#endif

namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 数据库访问工厂。
    /// <para>以 SQL Server 数据库方言组件集装配数据库访问实例，SQL 生成、参数绑定、自增 ID 取回与批量插入均按 SQL Server 语义执行；
    /// NETFRAMEWORK 目标经 System.Data.SqlClient 提供连接与命令，其余目标经 Microsoft.Data.SqlClient。</para>
    /// </summary>
    public sealed class SqlAccessFactory : DbAccessFactoryBase
    {
        /// <summary>
        /// SQL Server 数据库方言组件集。
        /// </summary>
        public override DbAccessProviderFactory ProviderFactory => SqlAccessProviderFactory.Instance;

        /// <summary>
        /// 初始化 SQL Server 数据库访问工厂。
        /// </summary>
        /// <param name="connectionOptions">连接选项。</param>
        public SqlAccessFactory(DbConnectionOptions connectionOptions) : base(connectionOptions)
        {
        }

        /// <summary>
        /// 创建 SQL Server 数据库访问工厂。
        /// </summary>
        /// <param name="connectionString">连接字符串。</param>
        public static IDbAccessFactory CreateSqlServerFactory(string connectionString)
        {
            Guard.ThrowIfNullOrWhiteSpace(connectionString, nameof(connectionString));

            var connectionOptions = new DbConnectionOptions() { ConnectionString = connectionString };
            return new SqlAccessFactory(connectionOptions);
        }

        /// <summary>
        /// 创建 SQL Server 数据库访问工厂。
        /// </summary>
        /// <param name="configure">连接选项配置委托。</param>
        public static IDbAccessFactory CreateSqlServerFactory(Action<DbConnectionOptions> configure)
        {
            Guard.ThrowIfNull(configure, nameof(configure));

            var connectionOptions = new DbConnectionOptions();
            configure(connectionOptions);

            return new SqlAccessFactory(connectionOptions);
        }
    }
}
