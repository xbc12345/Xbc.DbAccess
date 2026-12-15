using System.Data.Common;

namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 数据库方言组件集。
    /// <para>集中提供 SQL Server 的提供程序工厂、参数构建器、SQL 构建器、SQL 方言与基于 SqlBulkCopy 的批量插入器组件单例，由数据库访问工厂组装调用。</para>
    /// </summary>
    public sealed class SqlServerAccessProviderFactory : DbAccessProviderFactory
    {
        /// <summary>
        /// SQL Server 数据库方言组件集实例。
        /// </summary>
        public static readonly SqlServerAccessProviderFactory Instance = new SqlServerAccessProviderFactory();

        /// <summary>
        /// 数据库提供程序工厂。
        /// </summary>
        public override DbProviderFactory DbProviderFactory => SqlClientFactory.Instance;

        /// <summary>
        /// 参数构建器。
        /// </summary>
        public override IDbParameterBuilder ParameterBuilder => SqlServerParameterBuilder.Instance;

        /// <summary>
        /// SQL 构建器。
        /// </summary>
        public override ISqlBuilder SqlBuilder => SqlServerSqlBuilder.Instance;

        /// <summary>
        /// SQL 方言。
        /// </summary>
        public override ISqlDialect SqlDialect => SqlServerDialect.Instance;

        /// <summary>
        /// 原生批量插入器（基于 <see cref="SqlBulkCopy"/>）。
        /// </summary>
        public override IDbBulkInserter BulkInserter => SqlServerBulkInserter.Instance;

        private SqlServerAccessProviderFactory()
        {
        }
    }
}
