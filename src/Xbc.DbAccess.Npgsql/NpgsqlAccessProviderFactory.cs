using Npgsql;
using System.Data.Common;

namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL 数据库方言组件集。
    /// <para>集中提供 PostgreSQL 的提供程序工厂、参数构建器、SQL 构建器、SQL 方言与基于 COPY BINARY 的 bulk 插入器组件单例，由数据库访问工厂组装调用。</para>
    /// </summary>
    public sealed class NpgsqlAccessProviderFactory : DbAccessProviderFactory
    {
        /// <summary>
        /// PostgreSQL 数据库方言组件集实例。
        /// </summary>
        public static readonly NpgsqlAccessProviderFactory Instance = new NpgsqlAccessProviderFactory();

        /// <summary>
        /// 数据库提供程序工厂。
        /// </summary>
        public override DbProviderFactory DbProviderFactory => NpgsqlFactory.Instance;

        /// <summary>
        /// 参数构建器。
        /// </summary>
        public override IDbParameterBuilder ParameterBuilder => NpgsqlParameterBuilder.Instance;

        /// <summary>
        /// SQL 构建器。
        /// </summary>
        public override ISqlBuilder SqlBuilder => NpgsqlSqlBuilder.Instance;

        /// <summary>
        /// SQL 方言。
        /// </summary>
        public override ISqlDialect SqlDialect => NpgsqlDialect.Instance;


        /// <summary>
        /// 原生 bulk 插入器（基于 COPY BINARY）。
        /// </summary>
        public override IDbBulkInserter BulkInserter => NpgsqlBulkInserter.Instance;

        private NpgsqlAccessProviderFactory()
        {
        }
    }
}
