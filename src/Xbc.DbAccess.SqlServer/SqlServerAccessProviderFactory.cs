using System.Data.Common;

namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 数据库方言组件集。
    /// </summary>
    public sealed class SqlServerAccessProviderFactory : DbAccessProviderFactory
    {
        /// <summary>
        /// SQL Server 数据库方言组件集实例。
        /// </summary>
        public static readonly SqlServerAccessProviderFactory Instance = new SqlServerAccessProviderFactory();

        /// <inheritdoc />
        public override DbProviderFactory DbProviderFactory => SqlClientFactory.Instance;

        /// <inheritdoc />
        public override IDbParameterBuilder ParameterBuilder => SqlServerParameterBuilder.Instance;

        /// <inheritdoc />
        internal override ISqlBuilder SqlBuilder => SqlServerSqlBuilder.Instance;

        /// <inheritdoc />
        internal override ISqlDialect SqlDialect => SqlServerDialect.Instance;

        /// <inheritdoc />
        /// <remarks>基于 <see cref="SqlBulkCopy"/>。</remarks>
        public override IDbBulkInserter BulkInserter => SqlServerBulkInserter.Instance;

        private SqlServerAccessProviderFactory()
        {
        }
    }
}
