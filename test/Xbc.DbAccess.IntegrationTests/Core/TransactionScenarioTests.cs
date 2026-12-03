using System.Data;
using Xbc.DbAccess.Entity;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// 嵌套事务（保存点）的真库回归：框架在活动事务内再次 BeginTransactionAsync 时创建保存点子事务，
    /// 子提交 = 释放保存点（SqlServer/Oracle 无 RELEASE 语法，提交时自动释放）、子回滚 = ROLLBACK TO 保存点、
    /// 未完成即释放 = 自动回滚到保存点。外层回滚丢弃全部（含已释放保存点的变更）。
    /// <para>并锁定 bulk 的事务语义：原生 bulk 路径解包当前框架事务的连接与事务复用，与普通语句同事务参与回滚。</para>
    /// </summary>
    public abstract class TransactionScenarioTestsBase : RealDbTestBase
    {
        protected TransactionScenarioTestsBase(RealDbDialect dialect) : base(dialect)
        {
        }

        protected override Type[] EntityTypes => new[] { typeof(TxnJournal) };

        private EntitySet<TxnJournal> Journal => new EntitySet<TxnJournal>(DbAccess);

        /// <summary>事务内当前行数（环境路由到事务连接）。</summary>
        private Task<int> CountInTransactionAsync()
        {
            return DbAccess.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_txn_journal")}");
        }

        /// <summary>事务内按标记统计（环境路由到事务连接）。</summary>
        private Task<int> CountByTagAsync(string tag)
        {
            return DbAccess.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM {Qi("it_txn_journal")} WHERE {Qi("Tag")} = {P("tag")}",
                new[] { DbAccess.CreateParameter("tag", tag) });
        }

        [SkippableFact]
        public async Task NestedTransaction_InnerRollback_KeepsOuterChanges()
        {
            SkipIfDialectUnavailable();

            await using (var root = await DbAccess.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                await Journal.InsertAsync(new TxnJournal { Tag = "outer", Note = "n1" });
                Assert.Equal(1, await CountInTransactionAsync());

                // 子事务（保存点）：插入后回滚到保存点，子变更撤销、外层变更保留
                await using (var child = await DbAccess.BeginTransactionAsync())
                {
                    await Journal.InsertAsync(new TxnJournal { Tag = "inner", Note = "n2" });
                    Assert.Equal(2, await CountInTransactionAsync());
                    await child.RollbackAsync();
                }

                Assert.Equal(1, await CountInTransactionAsync());
                Assert.Equal(0, await CountByTagAsync("inner"));
                Assert.Equal(1, await CountByTagAsync("outer"));

                await root.CommitAsync();
            }

            // 提交后：仅外层变更落库
            Assert.Equal(1, await Journal.AsQuery().CountAsync());
            Assert.Equal(1, await Journal.Where(j => j.Tag == "outer").CountAsync());
        }

        [SkippableFact]
        public async Task NestedTransaction_InnerCommit_OuterRollback_DiscardsAll()
        {
            SkipIfDialectUnavailable();

            // 子提交释放保存点：变更并入外层事务，外层回滚后全部丢弃（无残留）
            await using (var root = await DbAccess.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                await Journal.InsertAsync(new TxnJournal { Tag = "outer", Note = "n1" });

                await using (var child = await DbAccess.BeginTransactionAsync())
                {
                    await Journal.InsertAsync(new TxnJournal { Tag = "inner", Note = "n2" });
                    await child.CommitAsync();
                }

                Assert.Equal(2, await CountInTransactionAsync());
                await root.RollbackAsync();
            }

            Assert.Equal(0, await Journal.AsQuery().CountAsync());
        }

        [SkippableFact]
        public async Task NestedTransaction_DisposeWithoutComplete_RollsBackToSavepoint()
        {
            SkipIfDialectUnavailable();

            await using (var root = await DbAccess.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                await Journal.InsertAsync(new TxnJournal { Tag = "outer", Note = "n1" });

                // 子事务未完成即释放（未 Commit/Rollback）：Dispose 自动回滚到保存点
                using (var child = await DbAccess.BeginTransactionAsync())
                {
                    await Journal.InsertAsync(new TxnJournal { Tag = "inner", Note = "n2" });
                    Assert.Equal(2, await CountInTransactionAsync());
                }

                Assert.Equal(1, await CountInTransactionAsync());
                await root.CommitAsync();
            }

            Assert.Equal(1, await Journal.AsQuery().CountAsync());
            Assert.Equal(1, await Journal.Where(j => j.Tag == "outer").CountAsync());
        }

        [SkippableFact]
        public async Task NestedTransaction_DeepNesting_TwoLevels_LifoSemantics()
        {
            SkipIfDialectUnavailable();

            await using (var root = await DbAccess.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                await Journal.InsertAsync(new TxnJournal { Tag = "root", Note = "n1" });

                await using (var child1 = await DbAccess.BeginTransactionAsync())
                {
                    await Journal.InsertAsync(new TxnJournal { Tag = "level1", Note = "n2" });

                    await using (var child2 = await DbAccess.BeginTransactionAsync())
                    {
                        await Journal.InsertAsync(new TxnJournal { Tag = "level2", Note = "n3" });
                        Assert.Equal(3, await CountInTransactionAsync());
                        await child2.RollbackAsync();
                    }

                    // level2 回滚不影响 level1；level1 提交（释放保存点）并入外层
                    Assert.Equal(2, await CountInTransactionAsync());
                    await child1.CommitAsync();
                }

                Assert.Equal(2, await CountInTransactionAsync());
                await root.CommitAsync();
            }

            // 提交后：root + level1 落库，level2 已丢弃
            var tags = (await Journal.AsQuery().ToListAsync()).Select(j => j.Tag).OrderBy(t => t).ToArray();
            Assert.Equal(new[] { "level1", "root" }, tags);
        }

        [SkippableFact]
        public async Task BulkInsert_ParticipatesInAmbientTransaction()
        {
            SkipIfDialectUnavailable();

            // bulk 的真库事务语义：原生路径（SqlBulkCopy / COPY / LOAD DATA）从框架事务包装器解包出当前
            // 提供程序连接与事务复用：与普通语句同事务，外层回滚一并撤销（含 SQLite 逐条路径的环境路由）
            await using (var root = await DbAccess.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                await Journal.InsertAsync(new TxnJournal { Tag = "ordinary", Note = "n1" });

                var bulkContext = new BulkInsertContext(
                    null, "it_txn_journal",
                    new[]
                    {
                        new BulkInsertColumn("Tag", typeof(string)),
                        new BulkInsertColumn("Note", typeof(string))
                    },
                    new[]
                    {
                        new object[] { "bulk_a", "b1" },
                        new object[] { "bulk_b", "b2" },
                        new object[] { "bulk_c", "b3" }
                    });
                await DbAccess.BulkInsertAsync(bulkContext);

                // 事务内可见：普通插入 + bulk 三行
                Assert.Equal(4, await CountInTransactionAsync());
                await root.RollbackAsync();
            }

            // 回滚后：bulk 与普通插入一并撤销（bulk 未留下独立事务的残留）
            Assert.Equal(0, await Journal.AsQuery().CountAsync());
        }

        #region 测试实体

        /// <summary>事务场景日志实体（本测试类专属，表名 it_txn_journal）。</summary>
        [Table("it_txn_journal")]
        public class TxnJournal
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Tag { get; set; }

            public string Note { get; set; }
        }

        #endregion
    }

    /// <summary>嵌套事务场景的 PostgreSQL 真库用例。</summary>
    public class PgSqlTransactionScenarioTests : TransactionScenarioTestsBase
    {
        public PgSqlTransactionScenarioTests() : base(PgSql)
        {
        }
    }

    /// <summary>嵌套事务场景的 SQL Server 真库用例。</summary>
    public class SqlServerTransactionScenarioTests : TransactionScenarioTestsBase
    {
        public SqlServerTransactionScenarioTests() : base(RealDbDialect.SqlServer)
        {
        }
    }

    /// <summary>嵌套事务场景的 MySQL 真库用例。</summary>
    public class MySqlTransactionScenarioTests : TransactionScenarioTestsBase
    {
        public MySqlTransactionScenarioTests() : base(RealDbDialect.MySql)
        {
        }
    }

    /// <summary>嵌套事务场景的 Oracle 真库用例。</summary>
    public class OracleTransactionScenarioTests : TransactionScenarioTestsBase
    {
        public OracleTransactionScenarioTests() : base(RealDbDialect.Oracle)
        {
        }
    }

    /// <summary>嵌套事务场景的 SQLite 真库用例（本地文件数据库，恒可用）。</summary>
    public class SqliteTransactionScenarioTests : TransactionScenarioTestsBase
    {
        public SqliteTransactionScenarioTests() : base(RealDbDialect.Sqlite)
        {
        }
    }
}
