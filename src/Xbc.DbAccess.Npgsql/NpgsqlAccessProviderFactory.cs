using Npgsql;
using System.Data.Common;

namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL 数据库方言组件集。
    /// </summary>
    public sealed class NpgsqlAccessProviderFactory : DbAccessProviderFactory
    {
        /// <summary>
        /// PostgreSQL 数据库方言组件集实例。
        /// </summary>
        public static readonly NpgsqlAccessProviderFactory Instance = new NpgsqlAccessProviderFactory();

        /// <inheritdoc />
        public override DbProviderFactory DbProviderFactory => NpgsqlFactory.Instance;

        /// <inheritdoc />
        public override IDbParameterBuilder ParameterBuilder => NpgsqlParameterBuilder.Instance;

        /// <inheritdoc />
        internal override ISqlBuilder SqlBuilder => NpgsqlSqlBuilder.Instance;

        /// <inheritdoc />
        internal override ISqlDialect SqlDialect => NpgsqlDialect.Instance;

        /// <inheritdoc />
        /// <remarks>基于 COPY BINARY。</remarks>
        public override IDbBulkInserter BulkInserter => NpgsqlBulkInserter.Instance;

        private NpgsqlAccessProviderFactory()
        {
        }
    }
}
