using Xbc.DbAccess.Entity;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// 查询去重（Distinct）的真库回归：五方言上三路径的 DISTINCT 出口形态：
    /// 实体全列包裹（无状态 / 纯排序 / 窗口内层先去重后取页 / Keyset 先去重再键集定位 / 聚合子查询包裹）、
    /// Select 前对源全列去重与 Select 后对投影列去重的分叉（Select 前 = 源行集、Select 后 = 裁剪外层前缀）、分组裁剪外层前缀（窗口态豁免守卫）。
    /// <para>SQL Server / Oracle 子类额外覆盖低版本兼容路径（ROW_NUMBER 包裹 / ROWNUM 三层嵌套）与 DISTINCT 层的组合。</para>
    /// </summary>
    public abstract class DistinctTestsBase : RealDbTestBase
    {
        protected DistinctTestsBase(RealDbDialect dialect) : base(dialect)
        {
        }

        protected override Type[] EntityTypes => new[] { typeof(DistinctUser) };

        /// <summary>
        /// 种子数据（8 行）：Shanghai×3、Beijing×3、Paris×1、London×1；国家 CN×6、FR×1、UK×1。
        /// 城市分组计数 (3,3,1,1) 使纯聚合投影的客户端行集可重复，DISTINCT 折叠后为 (3,1)。
        /// </summary>
        private async Task SeedAsync(EntitySet<DistinctUser> entitySet)
        {
            var rows = new List<DistinctUser>
            {
                new DistinctUser { Name = "Alice", City = "Shanghai", Country = "CN", Amount = 100 },
                new DistinctUser { Name = "Bob", City = "Shanghai", Country = "CN", Amount = 200 },
                new DistinctUser { Name = "Cara", City = "Shanghai", Country = "CN", Amount = 300 },
                new DistinctUser { Name = "Dave", City = "Beijing", Country = "CN", Amount = 400 },
                new DistinctUser { Name = "Eve", City = "Beijing", Country = "CN", Amount = 500 },
                new DistinctUser { Name = "Frank", City = "Beijing", Country = "CN", Amount = 600 },
                new DistinctUser { Name = "Grace", City = "Paris", Country = "FR", Amount = 700 },
                new DistinctUser { Name = "Henry", City = "London", Country = "UK", Amount = 800 }
            };
            await entitySet.InsertRangeAsync(rows);
        }

        /// <summary>全行重复源（含 Id，×2）：16 行 → 全列 DISTINCT 去重为 8 行。</summary>
        private IEntityQuery<DistinctUser> DuplicateFullSource()
        {
            var columns = string.Join(", ", new[] { "Id", "Name", "City", "Country", "Amount" }.Select(Qi));
            var sql = $"SELECT {columns} FROM {Qi("it_distinct_user")} UNION ALL SELECT {columns} FROM {Qi("it_distinct_user")}";
            return DbAccess.FromSql<DistinctUser>(sql);
        }

        /// <summary>城市对重复源（部分列，×2）：16 行 → 全列 DISTINCT 去重为 4 个唯一城市对。</summary>
        private IEntityQuery<DistinctUser> DuplicatePairSource()
        {
            var pairColumns = $"{Qi("City")}, {Qi("Country")}";
            var sql = $"SELECT {pairColumns} FROM {Qi("it_distinct_user")} UNION ALL SELECT {pairColumns} FROM {Qi("it_distinct_user")}";
            return DbAccess.FromSql<DistinctUser>(sql);
        }

        #region 实体路径

        [SkippableFact]
        public async Task Entity_Distinct_NoState_DedupesDuplicateRows()
        {
            SkipIfDialectUnavailable();
            await SeedAsync(new EntitySet<DistinctUser>(DbAccess));

            Assert.Equal(16, await DuplicateFullSource().CountAsync());

            // SELECT DISTINCT * FROM (查询) 别名：全行重复折叠（含 Id 重复对）
            var rows = await DuplicateFullSource().Distinct().ToListAsync();

            Assert.Equal(8, rows.Count);
            Assert.Equal(1, rows.Count(u => u.Name == "Alice"));
        }

        [SkippableFact]
        public async Task Entity_Distinct_WithOrdering_DedupThenSort()
        {
            SkipIfDialectUnavailable();
            await SeedAsync(new EntitySet<DistinctUser>(DbAccess));

            // SELECT DISTINCT * FROM (查询) 别名 ORDER BY …：DISTINCT 层以 * 暴露全列，外层排序引用合法
            var rows = await DuplicatePairSource()
                .Distinct()
                .OrderBy(u => u.City)
                .ThenBy(u => u.Country)
                .ToListAsync();

            Assert.Equal(new[] { "Beijing", "London", "Paris", "Shanghai" }, rows.Select(u => u.City));
        }

        [SkippableFact]
        public async Task Entity_DistinctThenWindow_DedupesBeforePaging()
        {
            SkipIfDialectUnavailable();
            await SeedAsync(new EntitySet<DistinctUser>(DbAccess));

            // 正确顺序（必须按先 Distinct 后 Skip/Take 的顺序）：语义是去重后的稳定页，OFFSET 作用于去重后行集（4 行），
            // 若误作先取页后去重，offset 将作用于 16 行重复源
            var page = await DuplicatePairSource()
                .Distinct()
                .OrderBy(u => u.City)
                .ThenBy(u => u.Country)
                .Skip(1)
                .Take(2)
                .ToListAsync();

            Assert.Equal(new[] { "London", "Paris" }, page.Select(u => u.City));
        }

        [SkippableFact]
        public async Task Entity_DistinctThenWindow_Count_MatchesDedupedPage()
        {
            SkipIfDialectUnavailable();
            await SeedAsync(new EntitySet<DistinctUser>(DbAccess));

            // 窗口态聚合终结与列表终结对同一链给出一致的行集：COUNT = 去重页行数（2），非原始页去重（1）
            var count = await DuplicatePairSource()
                .Distinct()
                .OrderBy(u => u.City)
                .ThenBy(u => u.Country)
                .Skip(1)
                .Take(2)
                .CountAsync();

            Assert.Equal(2, count);
        }

        [SkippableFact]
        public async Task Entity_Distinct_Count_MatchesDistinctRows()
        {
            SkipIfDialectUnavailable();
            await SeedAsync(new EntitySet<DistinctUser>(DbAccess));

            // 聚合子查询包裹：SELECT COUNT(*) FROM (SELECT DISTINCT …) 别名，与 EF Core Distinct().Count() 一致
            Assert.Equal(16, await DuplicatePairSource().CountAsync());
            Assert.Equal(4, await DuplicatePairSource().Distinct().CountAsync());
        }

        [SkippableFact]
        public async Task Entity_Distinct_Keyset_PaginatesDedupedRows()
        {
            SkipIfDialectUnavailable();
            await SeedAsync(new EntitySet<DistinctUser>(DbAccess));

            // Keyset + Distinct：先去重再键集定位（重复行会虚增 OFFSET 行数导致翻页漂移）
            var query = DuplicatePairSource()
                .OrderBy(u => u.City)
                .ThenBy(u => u.Country)
                .Distinct();

            var firstPage = await query.KeysetAfterAsync(null, 2);
            Assert.Equal(new[] { "Beijing", "London" }, firstPage.Select(u => u.City));

            var secondPage = await query.KeysetAfterAsync(firstPage[1], 2);
            Assert.Equal(new[] { "Paris", "Shanghai" }, secondPage.Select(u => u.City));
        }

        #endregion

        #region 投影路径（Select 前对源全列去重、Select 后对投影列去重）

        [SkippableFact]
        public async Task Projection_AfterSelect_DistinctOnProjectionColumns()
        {
            SkipIfDialectUnavailable();
            await SeedAsync(new EntitySet<DistinctUser>(DbAccess));

            // Select 之后调用（对投影列去重）：外层裁剪前缀 SELECT DISTINCT 投影列组，
            // 8 行源投影为 4 个唯一城市对（Shanghai×3、Beijing×3 折叠）
            var rows = await new EntitySet<DistinctUser>(DbAccess).AsQuery()
                .Select(u => new { u.City, u.Country })
                .Distinct()
                .ToListAsync();

            Assert.Equal(4, rows.Count);
            Assert.Equal(new[] { "Beijing", "London", "Paris", "Shanghai" }, rows.Select(r => r.City).OrderBy(c => c));
        }

        [SkippableFact]
        public async Task Projection_BeforeSelect_DistinctOnSourceColumns()
        {
            SkipIfDialectUnavailable();
            await SeedAsync(new EntitySet<DistinctUser>(DbAccess));

            // Select 之前调用（对源全列去重）：源查询 DISTINCT 化，源全行因 Id 唯一不会重复，
            // 去重后投影不再折叠（8 行）；与 Select 后调用（4 行）对照证明去重列集的分叉
            var rows = await new EntitySet<DistinctUser>(DbAccess).AsQuery()
                .Distinct()
                .Select(u => new { u.City, u.Country })
                .ToListAsync();

            Assert.Equal(8, rows.Count);
        }

        [SkippableFact]
        public async Task Projection_BeforeSelect_Window_DedupThenPageThenProject()
        {
            SkipIfDialectUnavailable();
            await SeedAsync(new EntitySet<DistinctUser>(DbAccess));

            // Select 之前的 DISTINCT + 窗口：DISTINCT 内层在窗口之内（全列去重 → 取页 → 投影）
            var rows = await DuplicatePairSource()
                .Distinct()
                .OrderBy(u => u.City)
                .ThenBy(u => u.Country)
                .Skip(1)
                .Take(2)
                .Select(u => new { u.City, u.Country })
                .ToListAsync();

            Assert.Equal(new[] { "London", "Paris" }, rows.Select(r => r.City));
        }

        #endregion

        #region 分组路径（裁剪外层前缀；窗口态豁免守卫）

        [SkippableFact]
        public async Task Group_AfterSelect_PureAggregateDistinct_FoldsDuplicateRows()
        {
            SkipIfDialectUnavailable();
            await SeedAsync(new EntitySet<DistinctUser>(DbAccess));

            // 纯聚合投影（只选聚合、不选键列）裁剪后行可重复：城市分组计数 (3,3,1,1) → DISTINCT 折叠为 (3,1)
            var rows = await new EntitySet<DistinctUser>(DbAccess).AsQuery()
                .GroupBy(u => u.City)
                .Select(g => new { Cnt = g.Count() })
                .Distinct()
                .ToListAsync();

            Assert.Equal(2, rows.Count);
            Assert.Equal(1, rows.Count(r => r.Cnt == 3));
            Assert.Equal(1, rows.Count(r => r.Cnt == 1));

            // 对照：无 DISTINCT 时 4 行（3,3,1,1）
            var unfolded = await new EntitySet<DistinctUser>(DbAccess).AsQuery()
                .GroupBy(u => u.City)
                .Select(g => new { Cnt = g.Count() })
                .ToListAsync();
            Assert.Equal(4, unfolded.Count);
        }

        [SkippableFact]
        public async Task Group_AfterSelect_WithKeyDistinct_NoOpRedundant()
        {
            SkipIfDialectUnavailable();
            await SeedAsync(new EntitySet<DistinctUser>(DbAccess));

            // 投影含键列：键列在分组 SELECT 中不会重复，DISTINCT 退化为无害冗余（语义始终正确，行数不变）
            var rows = await new EntitySet<DistinctUser>(DbAccess).AsQuery()
                .GroupBy(u => u.City)
                .Select(g => new { City = g.Key, Cnt = g.Count() })
                .Distinct()
                .ToListAsync();

            Assert.Equal(4, rows.Count);
            Assert.Equal(new[] { "Beijing", "London", "Paris", "Shanghai" }, rows.Select(r => r.City).OrderBy(c => c));
        }

        [SkippableFact]
        public async Task Group_WindowThenDistinct_ExemptFromGuard()
        {
            SkipIfDialectUnavailable();
            await SeedAsync(new EntitySet<DistinctUser>(DbAccess));

            // 分组路径豁免窗口守卫：键列在分组层不会重复，DISTINCT 只有组页后的裁剪外层才有实际去重效果，
            // 位置不会重复（窗口外层，先取组页后去重），窗口态调用合法
            var rows = await new EntitySet<DistinctUser>(DbAccess).AsQuery()
                .GroupBy(u => u.City)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key)
                .Skip(1)
                .Take(2)
                .Select(g => new { City = g.Key, Cnt = g.Count() })
                .Distinct()
                .ToListAsync();

            // 组序（Count DESC, City ASC）：Beijing(3), Shanghai(3), London(1), Paris(1)；窗口 [1,3) = Shanghai, London，
            // 外层 ORDER BY（聚合别名 DESC, 键列 ASC）经 DISTINCT 前缀后仍确定（引用均在投影列集内）
            Assert.Equal(2, rows.Count);
            Assert.Equal(new[] { "Shanghai", "London" }, rows.Select(r => r.City));
        }

        [SkippableFact]
        public async Task Group_BeforeGroupBy_CountAsync_StateEffective()
        {
            SkipIfDialectUnavailable();
            await SeedAsync(new EntitySet<DistinctUser>(DbAccess));

            // Distinct 在 GroupBy 之前调用（作用于客户端所见行集而非源行集）：源行不去重，组数不受影响（语义空转但状态真实生效于 SQL）
            Assert.Equal(3, await new EntitySet<DistinctUser>(DbAccess).AsQuery().GroupBy(u => u.Country).CountAsync());
            Assert.Equal(3, await new EntitySet<DistinctUser>(DbAccess).AsQuery().Distinct().GroupBy(u => u.Country).CountAsync());
        }

        #endregion

        #region 低版本兼容路径（版本分支部方言）

        [SkippableFact]
        public async Task DistinctThenWindow_UnknownServerVersion_CompatSql_ExecutesOnNewServer()
        {
            SkipIfDialectUnavailable();
            // 兼容路径仅存在于版本分支部方言：SQL Server（ROW_NUMBER 包裹）、Oracle（ROWNUM 三层嵌套）；
            // 其余方言恒为 LIMIT/OFFSET，无版本分支可测
            Skip.IfNot(Dialect is RealDbDialect.SqlServer or RealDbDialect.Oracle,
                $"{Dialect} 的窗口 SQL 与服务器版本无关，无兼容路径。");

            // 版本探测固定返回 MajorVersion == 0：构建器必走兼容形态包裹 DISTINCT 内层，
            // 在新版本真库上验证「兼容包裹 × DISTINCT」组合 SQL 的可执行性与结果正确性
            using var legacyDbAccess = CreateLegacyVersionDbAccess();
            await SeedAsync(new EntitySet<DistinctUser>(legacyDbAccess));

            var pairColumns = $"{Qi("City")}, {Qi("Country")}";
            var sql = $"SELECT {pairColumns} FROM {Qi("it_distinct_user")} UNION ALL SELECT {pairColumns} FROM {Qi("it_distinct_user")}";
            var page = await legacyDbAccess.FromSql<DistinctUser>(sql)
                .Distinct()
                .OrderBy(u => u.City)
                .ThenBy(u => u.Country)
                .Skip(1)
                .Take(2)
                .ToListAsync();

            Assert.Equal(new[] { "London", "Paris" }, page.Select(u => u.City));
        }

        #endregion

        #region 测试实体

        /// <summary>去重回归测试实体（本测试类专属，表名 it_distinct_user）。</summary>
        [Table("it_distinct_user")]
        public class DistinctUser
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; }

            public string City { get; set; }

            public string Country { get; set; }

            public int Amount { get; set; }
        }

        #endregion
    }

    /// <summary>去重回归的 PostgreSQL 真库用例。</summary>
    public class PgSqlDistinctTests : DistinctTestsBase
    {
        public PgSqlDistinctTests() : base(PgSql)
        {
        }
    }

    /// <summary>去重回归的 SQL Server 真库用例。</summary>
    public class SqlServerDistinctTests : DistinctTestsBase
    {
        public SqlServerDistinctTests() : base(RealDbDialect.SqlServer)
        {
        }
    }

    /// <summary>去重回归的 MySQL 真库用例。</summary>
    public class MySqlDistinctTests : DistinctTestsBase
    {
        public MySqlDistinctTests() : base(RealDbDialect.MySql)
        {
        }
    }

    /// <summary>去重回归的 Oracle 真库用例。</summary>
    public class OracleDistinctTests : DistinctTestsBase
    {
        public OracleDistinctTests() : base(RealDbDialect.Oracle)
        {
        }
    }

    /// <summary>去重回归的 SQLite 真库用例（本地文件数据库，恒可用）。</summary>
    public class SqliteDistinctTests : DistinctTestsBase
    {
        public SqliteDistinctTests() : base(RealDbDialect.Sqlite)
        {
        }
    }
}
