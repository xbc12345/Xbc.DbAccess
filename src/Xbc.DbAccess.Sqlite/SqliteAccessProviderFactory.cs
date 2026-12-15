using System.Data.Common;

namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite 数据库方言组件集。
    /// <para>集中提供 SQLite 的提供程序工厂、参数构建器、SQL 构建器与 SQL 方言组件单例，由数据库访问工厂组装调用。</para>
    /// <para>驱动按目标框架划分：net462/net471（.NET Framework）经 System.Data.SQLite，
    /// net8.0/netstandard2.0 经 Microsoft.Data.Sqlite（该驱动不提供 DataAdapter，数据集查询由核心层回退读取器装载）。</para>
    /// </summary>
    public sealed class SqliteAccessProviderFactory : DbAccessProviderFactory
    {
        /// <summary>
        /// SQLite 数据库方言组件集实例。
        /// </summary>
        public static readonly SqliteAccessProviderFactory Instance = new SqliteAccessProviderFactory();

        /// <summary>
        /// 数据库提供程序工厂。
        /// </summary>
        public override DbProviderFactory DbProviderFactory => SqliteFactory.Instance;

        /// <summary>
        /// 参数构建器。
        /// </summary>
        public override IDbParameterBuilder ParameterBuilder => SqliteParameterBuilder.Instance;

        /// <summary>
        /// SQL 构建器。
        /// </summary>
        public override ISqlBuilder SqlBuilder => SqliteSqlBuilder.Instance;

        /// <summary>
        /// SQL 方言。
        /// </summary>
        public override ISqlDialect SqlDialect => SqliteDialect.Instance;


        private SqliteAccessProviderFactory()
        {
        }
    }
}
