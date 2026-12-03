using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// 服务器版本探测（<see cref="IDbAccessFactory.GetServerInfoAsync"/>）的真库回归：兼容路径的总开关
    /// （探测结果决定 SQL Server OFFSET/FETCH vs ROW_NUMBER 包裹、Oracle ROWNUM 分支），此前仅在分页兼容
    /// 用例中被间接执行。
    /// <para>探测字段真实性（ServerVersion 非空、版本号解析出有效主版本；Database 非空除 Oracle 外，
    /// ODP.NET 的 OracleConnection.Database 未设置 CurrentSchema 时返回空串）、
    /// 缓存复用同一探测任务（多调用者与并发调用共享，避免重复探测）、按 IDbAccess 读写连接的复用与归还不破坏探测。</para>
    /// </summary>
    public abstract class VersionProbeScenarioTestsBase : RealDbTestBase
    {
        protected VersionProbeScenarioTestsBase(RealDbDialect dialect) : base(dialect)
        {
        }

        protected override Type[] EntityTypes => Array.Empty<Type>();

        [SkippableFact]
        public async Task GetServerInfo_ProbesRealServer_AndCachesTask()
        {
            SkipIfDialectUnavailable();

            // 并发首调：共享同一探测任务（缓存任务由多个调用者共享，不重复探测）
            var probeTask1 = Factory.GetServerInfoAsync();
            var probeTask2 = Factory.GetServerInfoAsync();
            Assert.Same(probeTask1, probeTask2);

            var serverInfo = await probeTask1;
            Assert.Same(serverInfo, await probeTask2);

            // 探测字段真实性：真实库返回有效版本号（MajorVersion > 0，失败时按契约回退默认值 0）与版本串
            Assert.False(string.IsNullOrEmpty(serverInfo.ServerVersion), "ServerVersion 为空。");

            // Database 非空断言按方言放宽：ODP.NET 的 OracleConnection.Database 在未 ALTER SESSION
            // SET CURRENT_SCHEMA 时返回空串（提供程序行为），Oracle 的 Database 语义随提供程序允许为空
            if (Dialect != RealDbDialect.Oracle)
                Assert.False(string.IsNullOrEmpty(serverInfo.Database), "Database 为空。");

            Assert.True(serverInfo.MajorVersion > 0, $"主版本号未解析出有效值：{serverInfo.ServerVersion}");

            // 探测连接经池/工厂管理器借还：探测后继续正常执行查询（连接归还不影响后续使用）
            Assert.Equal(1, await DbAccess.ExecuteScalarAsync<int>("SELECT 1"));

            // 缓存稳定：查询后再取仍为同一实例（不因后续活动重新探测）
            Assert.Same(serverInfo, await Factory.GetServerInfoAsync());
        }
    }

    /// <summary>版本探测的 PostgreSQL 真库用例。</summary>
    public class PgSqlVersionProbeScenarioTests : VersionProbeScenarioTestsBase
    {
        public PgSqlVersionProbeScenarioTests() : base(PgSql)
        {
        }
    }

    /// <summary>版本探测的 SQL Server 真库用例。</summary>
    public class SqlServerVersionProbeScenarioTests : VersionProbeScenarioTestsBase
    {
        public SqlServerVersionProbeScenarioTests() : base(RealDbDialect.SqlServer)
        {
        }
    }

    /// <summary>版本探测的 MySQL 真库用例。</summary>
    public class MySqlVersionProbeScenarioTests : VersionProbeScenarioTestsBase
    {
        public MySqlVersionProbeScenarioTests() : base(RealDbDialect.MySql)
        {
        }
    }

    /// <summary>版本探测的 Oracle 真库用例。</summary>
    public class OracleVersionProbeScenarioTests : VersionProbeScenarioTestsBase
    {
        public OracleVersionProbeScenarioTests() : base(RealDbDialect.Oracle)
        {
        }
    }

    /// <summary>版本探测的 SQLite 真库用例（本地文件数据库，恒可用）。</summary>
    public class SqliteVersionProbeScenarioTests : VersionProbeScenarioTestsBase
    {
        public SqliteVersionProbeScenarioTests() : base(RealDbDialect.Sqlite)
        {
        }
    }
}
