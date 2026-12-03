using MySqlConnector;
using System.Data.Common;

namespace Xbc.DbAccess.MySql
{
    /// <summary>
    /// MySQL 数据库方言组件集。
    /// <para>集中提供 MySQL 的提供程序工厂、参数构建器、SQL 构建器、SQL 方言与基于 MySqlBulkCopy 的 bulk 插入器组件单例，由数据库访问工厂组装调用。</para>
    /// </summary>
    public sealed class MySqlAccessProviderFactory : DbAccessProviderFactory
    {
        /// <summary>
        /// MySQL 数据库方言组件集实例。
        /// </summary>
        public static readonly MySqlAccessProviderFactory Instance = new MySqlAccessProviderFactory();

        /// <summary>
        /// 数据库提供程序工厂。
        /// </summary>
        public override DbProviderFactory DbProviderFactory => MySqlConnectorFactory.Instance;

        /// <summary>
        /// 参数构建器。
        /// </summary>
        public override IDbParameterBuilder ParameterBuilder => MySqlParameterBuilder.Instance;

        /// <summary>
        /// SQL 构建器。
        /// </summary>
        public override ISqlBuilder SqlBuilder => MySqlSqlBuilder.Instance;

        /// <summary>
        /// SQL 方言。
        /// </summary>
        public override ISqlDialect SqlDialect => MySqlDialect.Instance;


        /// <summary>
        /// 原生 bulk 插入器（基于 MySqlConnector 的 <see cref="MySqlBulkCopy"/>）。
        /// </summary>
        public override IDbBulkInserter BulkInserter => MySqlBulkInserter.Instance;

        private MySqlAccessProviderFactory()
        {
        }
    }
}
