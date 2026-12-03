using Xbc.DbAccess.Entity;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// Upsert 方言语义的真库回归（契约注释声明的方言分叉此前未经真库锁定）。
    /// <para>主键不同但唯一键相撞的实体执行 UpsertAsync 时，MySQL 的冲突判定覆盖所有唯一键
    /// （ON DUPLICATE KEY UPDATE），命中唯一键走更新路径（受影响 2 行、冲突行被更新、主键不覆盖）。</para>
    /// <para>其余方言为严格主键冲突（ON CONFLICT(主键) / MERGE ON 主键），唯一键撞车抛驱动唯一约束异常、数据不变。</para>
    /// <para>唯一索引经原生 DDL 建立（不依赖实体特性）。</para>
    /// </summary>
    public abstract class UpsertDialectScenarioTestsBase : RealDbTestBase
    {
        protected UpsertDialectScenarioTestsBase(RealDbDialect dialect) : base(dialect)
        {
        }

        protected override Type[] EntityTypes => new[] { typeof(UpsertProbe) };

        public override async Task InitializeAsync()
        {
            await base.InitializeAsync();
            await DbAccess.ExecuteNonQueryAsync($"CREATE UNIQUE INDEX {Qi("ux_upsert_probe_code")} ON {Qi("it_upsert_probe")} ({Qi("Code")})");
        }

        [SkippableFact]
        public async Task Upsert_UniqueKeyCollision_PerDialectSemantics()
        {
            SkipIfDialectUnavailable();
            var entitySet = new EntitySet<UpsertProbe>(DbAccess);

            // 种子：Id 自增回填 = 1，唯一键 Code = "A"
            var seeded = new UpsertProbe { Code = "A", Name = "first" };
            await entitySet.InsertAsync(seeded);
            Assert.Equal(1, seeded.Id);

            // 主键不同（显式 Id = 2，不回填）但唯一键相撞（Code = "A"）的 Upsert
            var colliding = new UpsertProbe { Id = 2, Code = "A", Name = "second" };

            if (Dialect == RealDbDialect.MySql)
            {
                // MySQL：ON DUPLICATE KEY UPDATE 的冲突判定覆盖所有唯一键，命中唯一键走更新路径，
                // 受影响行数 2，冲突行（Id=1）的非主键列被更新、主键不覆盖
                var affected = await entitySet.UpsertAsync(colliding);
                Assert.Equal(2, affected);

                Assert.Equal(1, await entitySet.AsQuery().CountAsync());
                var row = await entitySet.FindAsync(1);
                Assert.Equal("second", row.Name);
                Assert.Null(await entitySet.FindAsync(2));
            }
            else
            {
                // 其余方言：严格主键冲突（冲突目标 = 主键），主键不撞则走插入路径，唯一键撞车抛驱动唯一约束异常
                await Assert.ThrowsAnyAsync<Exception>(() => entitySet.UpsertAsync(colliding));

                Assert.Equal(1, await entitySet.AsQuery().CountAsync());
                var row = await entitySet.FindAsync(1);
                Assert.Equal("first", row.Name);
            }
        }

        #region 测试实体

        /// <summary>Upsert 方言场景实体（本测试类专属，表名 it_upsert_probe；Code 列带唯一索引，索引经 DDL 建立）。</summary>
        [Table("it_upsert_probe")]
        public class UpsertProbe
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Code { get; set; }

            public string Name { get; set; }
        }

        #endregion
    }

    /// <summary>Upsert 方言场景的 PostgreSQL 真库用例。</summary>
    public class PgSqlUpsertDialectScenarioTests : UpsertDialectScenarioTestsBase
    {
        public PgSqlUpsertDialectScenarioTests() : base(PgSql)
        {
        }
    }

    /// <summary>Upsert 方言场景的 SQL Server 真库用例。</summary>
    public class SqlServerUpsertDialectScenarioTests : UpsertDialectScenarioTestsBase
    {
        public SqlServerUpsertDialectScenarioTests() : base(RealDbDialect.SqlServer)
        {
        }
    }

    /// <summary>Upsert 方言场景的 MySQL 真库用例。</summary>
    public class MySqlUpsertDialectScenarioTests : UpsertDialectScenarioTestsBase
    {
        public MySqlUpsertDialectScenarioTests() : base(RealDbDialect.MySql)
        {
        }
    }

    /// <summary>Upsert 方言场景的 Oracle 真库用例。</summary>
    public class OracleUpsertDialectScenarioTests : UpsertDialectScenarioTestsBase
    {
        public OracleUpsertDialectScenarioTests() : base(RealDbDialect.Oracle)
        {
        }
    }

    /// <summary>Upsert 方言场景的 SQLite 真库用例（本地文件数据库，恒可用）。</summary>
    public class SqliteUpsertDialectScenarioTests : UpsertDialectScenarioTestsBase
    {
        public SqliteUpsertDialectScenarioTests() : base(RealDbDialect.Sqlite)
        {
        }
    }
}
