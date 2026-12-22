using MySqlConnector;
using System.Data.Common;

namespace Xbc.DbAccess.MySql
{
    /// <summary>
    /// MySQL 数据库方言组件集。
    /// </summary>
    public sealed class MySqlAccessProviderFactory : DbAccessProviderFactory
    {
        /// <summary>
        /// MySQL 数据库方言组件集实例。
        /// </summary>
        public static readonly MySqlAccessProviderFactory Instance = new MySqlAccessProviderFactory();

        /// <inheritdoc />
        public override DbProviderFactory DbProviderFactory => MySqlConnectorFactory.Instance;

        /// <inheritdoc />
        public override IDbParameterBuilder ParameterBuilder => MySqlParameterBuilder.Instance;

        /// <inheritdoc />
        internal override ISqlBuilder SqlBuilder => MySqlSqlBuilder.Instance;

        /// <inheritdoc />
        internal override ISqlDialect SqlDialect => MySqlDialect.Instance;

        /// <inheritdoc />
        /// <remarks>基于 MySqlConnector 的 <see cref="MySqlBulkCopy"/>。</remarks>
        public override IDbBulkInserter BulkInserter => MySqlBulkInserter.Instance;

        private MySqlAccessProviderFactory()
        {
        }
    }
}
