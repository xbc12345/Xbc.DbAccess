namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite 数据库访问工厂。
    /// <para>以 SQLite 数据库方言组件集装配数据库访问实例，驱动按目标框架划分：
    /// net462/net471（.NET Framework）经 System.Data.SQLite，net8.0/netstandard2.0 经 Microsoft.Data.Sqlite；
    /// 方言不支持架构与批量插入器组件，实体批量插入按事务内逐条策略执行。</para>
    /// <para>Microsoft.Data.Sqlite 分支统一关闭其内置连接池（用户显式配置 Pooling 时尊重用户值）：
    /// 池化的底层会话存活会导致临时表等会话状态跨连接作用域残留，与框架自管连接池/连接作用域的会话边界语义冲突。</para>
    /// </summary>
    public sealed class SqliteAccessFactory : DbAccessFactoryBase
    {
        /// <summary>
        /// SQLite 数据库方言组件集。
        /// </summary>
        public override DbAccessProviderFactory ProviderFactory => SqliteAccessProviderFactory.Instance;

        /// <summary>
        /// 初始化 SQLite 数据库访问工厂。
        /// </summary>
        /// <param name="connectionOptions">连接选项。</param>
        public SqliteAccessFactory(DbConnectionOptions connectionOptions) : base(connectionOptions)
        {
#if !NETFRAMEWORK
            // Microsoft.Data.Sqlite 内置连接池默认开启：池化的底层会话存活导致临时表等会话状态跨连接作用域残留，
            // 与框架自管连接池/连接作用域的会话边界语义冲突；用户未显式配置 Pooling 时统一关闭，显式配置时尊重用户值
            var connectionString = connectionOptions?.ConnectionString;
            if (string.IsNullOrEmpty(connectionString))
                return;

            // 构建器 ContainsKey/Keys 返回"合法关键字全集"而非"已配置键"，须按连接串原文判定 Pooling 是否显式配置
            var hasExplicitPooling = connectionString
                .Split(';')
                .Any(pair => pair.Replace(" ", "").StartsWith("Pooling=", StringComparison.OrdinalIgnoreCase));
            if (!hasExplicitPooling)
            {
                var builder = new SqliteConnectionStringBuilder(connectionString) { Pooling = false };
                connectionOptions.ConnectionString = builder.ToString();
            }
#endif
        }

        /// <summary>
        /// 创建 SQLite 数据库访问工厂。
        /// </summary>
        /// <param name="connectionString">连接字符串。</param>
        public static IDbAccessFactory CreateSqliteFactory(string connectionString)
        {
            Guard.ThrowIfNullOrWhiteSpace(connectionString, nameof(connectionString));

            var connectionOptions = new DbConnectionOptions { ConnectionString = connectionString };
            return new SqliteAccessFactory(connectionOptions);
        }

        /// <summary>
        /// 创建 SQLite 数据库访问工厂。
        /// </summary>
        /// <param name="configure">连接选项配置委托。</param>
        public static IDbAccessFactory CreateSqliteFactory(Action<DbConnectionOptions> configure)
        {
            Guard.ThrowIfNull(configure, nameof(configure));

            var connectionOptions = new DbConnectionOptions();
            configure(connectionOptions);

            return new SqliteAccessFactory(connectionOptions);
        }
    }
}
