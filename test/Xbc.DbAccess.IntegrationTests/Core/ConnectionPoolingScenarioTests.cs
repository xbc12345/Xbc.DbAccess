using Xbc.DbAccess.Entity;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// 连接池的真库回归（单元层全用 mock 连接，池行为只有真实提供程序连接才有意义）：
    /// 预热与借还循环的统计计数（TotalRequests/TotalHits/TotalCreated 互斥恒等式）、
    /// 并发借用的排队复用（Max 池容量约束下连接数不超限、归还后回收）、
    /// 池耗尽等待超时抛 <see cref="PoolingDbConnectionExhaustedException"/>、
    /// 事务借出/提交归还后连接回空闲队列且数据可见。
    /// <para>池实例由 <see cref="RealDbTestBase.CreatePooledDbAccessFactory"/> 自建（基类主实例固定禁池）。</para>
    /// </summary>
    public abstract class ConnectionPoolingScenarioTestsBase : RealDbTestBase
    {
        protected ConnectionPoolingScenarioTestsBase(RealDbDialect dialect) : base(dialect)
        {
        }

        protected override Type[] EntityTypes => new[] { typeof(PoolProbe) };

        /// <summary>触发懒预热（首次借用时才启动预创建任务）并等待 MinPoolSize 空闲连接就位，返回触发查询后的统计基线。</summary>
        private async Task<StatsBaseline> TriggerWarmupAndBaselineAsync(IDbAccessFactory factory, int minPoolSize)
        {
            using (var db = factory.Create())
            {
                await db.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_pool_probe")}");
            }

            // GetStatistics 返回一次性快照对象（非活引用），轮询须每次重新取快照
            for (var attempt = 0; attempt < 20; attempt++)
            {
                if (GetPoolStats(factory).IdleConnections >= minPoolSize)
                    return new StatsBaseline(GetPoolStats(factory));

                await Task.Delay(250);
            }

            Assert.True(GetPoolStats(factory).IdleConnections >= minPoolSize, $"池预热超时：空闲连接数 {GetPoolStats(factory).IdleConnections} < {minPoolSize}。");
            return new StatsBaseline(GetPoolStats(factory));
        }

        /// <summary>统计基线：预热触发查询之后、被测操作之前的计数快照（后续断言全部基于增量）。</summary>
        private readonly record struct StatsBaseline(long Requests, long Hits, long Created, long Exhausted)
        {
            public StatsBaseline(PoolingDbConnectionStatistics stats)
                : this(stats.TotalRequests, stats.TotalHits, stats.TotalCreated, stats.TotalExhausted)
            {
            }
        }

        private static PoolingDbConnectionStatistics GetPoolStats(IDbAccessFactory factory)
        {
            return Assert.IsAssignableFrom<PoolingDbConnectionStatistics>(factory.ConnectionManager.GetStatistics());
        }

        [SkippableFact]
        public async Task Pool_Statistics_RequestHitReleaseCycle()
        {
            SkipIfDialectUnavailable();
            using var factory = CreatePooledDbAccessFactory(minPoolSize: 1, maxPoolSize: 2, connectionWaitTimeout: TimeSpan.FromSeconds(3));

            // 触发懒预热（MinPoolSize 异步建 1 条空闲连接），基线之后发起一次借用查询
            var baseline = await TriggerWarmupAndBaselineAsync(factory, minPoolSize: 1);

            using (var db = factory.Create())
            {
                Assert.Equal(0, await db.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_pool_probe")}"));
            }

            // 归还后统计（新快照，增量断言）：1 请求 1 命中（命中预热连接），无创建无耗尽，Active 归 0。
            // 空闲连接数允许 1~2：首借触发的后台回补（deficit 启动快照）与借用现场创建并发，
            // 存活连接可达 Min+Max，超限由空闲清理收敛（PoolingDbConnectionManager 的文档化语义）
            var after = GetPoolStats(factory);
            Assert.Equal(baseline.Requests + 1, after.TotalRequests);
            Assert.Equal(baseline.Hits + 1, after.TotalHits);
            Assert.Equal(baseline.Created, after.TotalCreated);
            Assert.Equal(0, after.ActiveConnections);
            Assert.True(after.IdleConnections >= 1 && after.IdleConnections <= 2,
                $"空闲连接数越界：{after.IdleConnections}（Requests={after.TotalRequests}, Hits={after.TotalHits}, Created={after.TotalCreated}）");
            Assert.Equal(baseline.Exhausted, after.TotalExhausted);
        }

        [SkippableFact]
        public async Task Pool_ConcurrentBorrowing_QueuesAndRecyclesWithinMax()
        {
            SkipIfDialectUnavailable();
            // Max=2：6 个并发任务（各自独立 IDbAccess 实例，同一实例禁止并发）排队借用，
            // 物理连接数不超过 Max，归还后回收复用
            using var factory = CreatePooledDbAccessFactory(minPoolSize: 0, maxPoolSize: 2, connectionWaitTimeout: TimeSpan.FromSeconds(10));
            var baseline = new StatsBaseline(GetPoolStats(factory));

            var counts = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
            {
                using var db = factory.Create();
                return await db.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_pool_probe")}");
            }));

            Assert.All(counts, c => Assert.Equal(0, c));

            // 全部归还：Active 归 0，物理连接不超 Max，互斥恒等式成立（每请求恰一种结局）
            var after = GetPoolStats(factory);
            Assert.Equal(0, after.ActiveConnections);
            Assert.True(after.IdleConnections >= 1 && after.IdleConnections <= 2,
                $"空闲连接数越界：{after.IdleConnections}（Requests={after.TotalRequests}, Hits={after.TotalHits}, Created={after.TotalCreated}, Released={after.TotalReleased}, Recycled={after.TotalRecycled}, Exhausted={after.TotalExhausted}）");
            Assert.Equal(baseline.Requests + 6, after.TotalRequests);
            Assert.True(after.TotalCreated - baseline.Created <= 2, $"创建连接数超过池容量：{after.TotalCreated}");
            Assert.Equal(baseline.Exhausted, after.TotalExhausted);
            Assert.Equal(after.TotalRequests, after.TotalHits + after.TotalCreated + after.TotalExhausted + after.TotalCreateFailed + after.TotalCancelled);
        }

        [SkippableFact]
        public async Task Pool_Exhaustion_WaitsThenThrowsExhaustedException()
        {
            SkipIfDialectUnavailable();
            // Max=1 + 0.5 秒等待：唯一连接被事务占住，第二个请求排队等待超时 → PoolingDbConnectionExhaustedException
            using var factory = CreatePooledDbAccessFactory(minPoolSize: 1, maxPoolSize: 1, connectionWaitTimeout: TimeSpan.FromMilliseconds(500));
            var baseline = await TriggerWarmupAndBaselineAsync(factory, minPoolSize: 1);

            using var holder = factory.Create();
            await using (var occupying = await holder.BeginTransactionAsync())
            {
                Assert.Equal(1, GetPoolStats(factory).ActiveConnections);

                using var blocked = factory.Create();
                await Assert.ThrowsAsync<PoolingDbConnectionExhaustedException>(() =>
                    blocked.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_pool_probe")}"));

                Assert.Equal(baseline.Exhausted + 1, GetPoolStats(factory).TotalExhausted);
                await occupying.CommitAsync();
            }

            // 归还后恢复：新请求正常执行
            using var db = factory.Create();
            Assert.Equal(0, await db.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_pool_probe")}"));
            Assert.Equal(0, GetPoolStats(factory).ActiveConnections);
        }

        [SkippableFact]
        public async Task Pool_TransactionLifecycle_CommitReturnsConnectionToIdle()
        {
            SkipIfDialectUnavailable();
            using var factory = CreatePooledDbAccessFactory(minPoolSize: 1, maxPoolSize: 2, connectionWaitTimeout: TimeSpan.FromSeconds(3));
            var baseline = await TriggerWarmupAndBaselineAsync(factory, minPoolSize: 1);

            // 事务借出 → 写入 → 提交归还
            using (var db = factory.Create())
            {
                await using (var tran = await db.BeginTransactionAsync())
                {
                    Assert.Equal(1, GetPoolStats(factory).ActiveConnections);
                    await new EntitySet<PoolProbe>(db).InsertAsync(new PoolProbe { Name = "committed" });
                    await tran.CommitAsync();
                }

                Assert.Equal(0, GetPoolStats(factory).ActiveConnections);
            }

            // 提交后数据对池内其他连接可见（新借用的连接读到已提交行）
            using (var reader = factory.Create())
            {
                Assert.Equal(1, await reader.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_pool_probe")}"));
            }

            // Active 归 0（请求数不精确断言：事务开启、版本探测等内部借用路径方言各异，只断言借还终态）
            var after = GetPoolStats(factory);
            Assert.Equal(0, after.ActiveConnections);
            Assert.True(after.IdleConnections >= 1, $"空闲连接数为 0：Requests={after.TotalRequests}, Released={after.TotalReleased}, Recycled={after.TotalRecycled}");
        }

        #region 测试实体

        /// <summary>连接池场景探针实体（本测试类专属，表名 it_pool_probe）。</summary>
        [Table("it_pool_probe")]
        public class PoolProbe
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; }
        }

        #endregion
    }

    /// <summary>连接池场景的 PostgreSQL 真库用例。</summary>
    public class PgSqlConnectionPoolingScenarioTests : ConnectionPoolingScenarioTestsBase
    {
        public PgSqlConnectionPoolingScenarioTests() : base(PgSql)
        {
        }
    }

    /// <summary>连接池场景的 SQL Server 真库用例。</summary>
    public class SqlServerConnectionPoolingScenarioTests : ConnectionPoolingScenarioTestsBase
    {
        public SqlServerConnectionPoolingScenarioTests() : base(RealDbDialect.SqlServer)
        {
        }
    }

    /// <summary>连接池场景的 MySQL 真库用例。</summary>
    public class MySqlConnectionPoolingScenarioTests : ConnectionPoolingScenarioTestsBase
    {
        public MySqlConnectionPoolingScenarioTests() : base(RealDbDialect.MySql)
        {
        }
    }

    /// <summary>连接池场景的 Oracle 真库用例。</summary>
    public class OracleConnectionPoolingScenarioTests : ConnectionPoolingScenarioTestsBase
    {
        public OracleConnectionPoolingScenarioTests() : base(RealDbDialect.Oracle)
        {
        }
    }

    /// <summary>连接池场景的 SQLite 真库用例（本地文件数据库，恒可用）。</summary>
    public class SqliteConnectionPoolingScenarioTests : ConnectionPoolingScenarioTestsBase
    {
        public SqliteConnectionPoolingScenarioTests() : base(RealDbDialect.Sqlite)
        {
        }
    }
}
