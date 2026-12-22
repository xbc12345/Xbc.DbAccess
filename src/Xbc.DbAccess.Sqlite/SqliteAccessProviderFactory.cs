using System.Data.Common;

namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite 数据库方言组件集。
    /// <para>驱动按目标框架划分：net462/net471（.NET Framework）经 System.Data.SQLite，
    /// net8.0/netstandard2.0 经 Microsoft.Data.Sqlite（该驱动不提供 DataAdapter，数据集查询由核心层回退读取器装载）。</para>
    /// </summary>
    public sealed class SqliteAccessProviderFactory : DbAccessProviderFactory
    {
        /// <summary>
        /// SQLite 数据库方言组件集实例。
        /// </summary>
        public static readonly SqliteAccessProviderFactory Instance = new SqliteAccessProviderFactory();

        /// <inheritdoc />
        public override DbProviderFactory DbProviderFactory => SqliteFactory.Instance;

        /// <inheritdoc />
        public override IDbParameterBuilder ParameterBuilder => SqliteParameterBuilder.Instance;

        /// <inheritdoc />
        internal override ISqlBuilder SqlBuilder => SqliteSqlBuilder.Instance;

        /// <inheritdoc />
        internal override ISqlDialect SqlDialect => SqliteDialect.Instance;

        private SqliteAccessProviderFactory()
        {
        }
    }
}
