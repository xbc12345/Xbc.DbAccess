using System.Data.Common;
using Xbc.DbAccess.Entity;
using Xbc.DbAccess.MySql;
using Xbc.DbAccess.Oracle;
using Xbc.DbAccess.SqlServer;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// 查询去重（Distinct）的 SQLite 真库端到端测试 + 方言 SQL 快照：
    /// 实体/投影/分组三路径的 DISTINCT 出口形态（12 号设计 §4 出口矩阵）、列集锚定分叉（Select 前 = 源行集 / Select 后 = 投影列集）、
    /// 窗口包裹（先去重后取页）、分组外层前缀（窗口豁免）、聚合子查询包裹、Keyset/Include 组合、
    /// 窗口态消歧守卫（实体/投影抛、分组豁免）、复制式派生与幂等。
    /// </summary>
    public class EntityQueryDistinctTests : EntityTestBase
    {
        #region 测试实体

        [XbcDbEntity.Table("DistinctUsers")]
        public class UserEntity
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; } = string.Empty;

            public string City { get; set; }

            public string Country { get; set; }

            public int Amount { get; set; }

            // 1:N 导航：Include + Distinct 组合的测试载体
            [XbcDbEntity.Navigation(ThisKey = "Id", OtherKey = "UserId")]
            public List<OrderEntity> Orders { get; set; }
        }

        [XbcDbEntity.Table("DistinctOrders")]
        public class OrderEntity
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int OrderId { get; set; }

            public int UserId { get; set; }

            public string Product { get; set; }
        }

        #endregion

        protected override async Task InitializeDatabaseAsync()
        {
            await DbAccess.ExecuteNonQueryAsync(@"
                CREATE TABLE DistinctUsers (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    City TEXT NOT NULL,
                    Country TEXT NOT NULL,
                    Amount INTEGER NOT NULL
                );
                INSERT INTO DistinctUsers (Name, City, Country, Amount) VALUES ('Alice', 'Shanghai', 'CN', 100);
                INSERT INTO DistinctUsers (Name, City, Country, Amount) VALUES ('Bob', 'Shanghai', 'CN', 200);
                INSERT INTO DistinctUsers (Name, City, Country, Amount) VALUES ('Cara', 'Shanghai', 'CN', 300);
                INSERT INTO DistinctUsers (Name, City, Country, Amount) VALUES ('Dave', 'Beijing', 'CN', 400);
                INSERT INTO DistinctUsers (Name, City, Country, Amount) VALUES ('Eve', 'Beijing', 'CN', 500);
                INSERT INTO DistinctUsers (Name, City, Country, Amount) VALUES ('Frank', 'Beijing', 'CN', 600);
                INSERT INTO DistinctUsers (Name, City, Country, Amount) VALUES ('Grace', 'Paris', 'FR', 700);
                INSERT INTO DistinctUsers (Name, City, Country, Amount) VALUES ('Henry', 'London', 'UK', 800);

                CREATE TABLE DistinctOrders (
                    OrderId INTEGER PRIMARY KEY AUTOINCREMENT,
                    UserId INTEGER NOT NULL,
                    Product TEXT NOT NULL
                );
                INSERT INTO DistinctOrders (UserId, Product) VALUES (1, 'Book');
                INSERT INTO DistinctOrders (UserId, Product) VALUES (1, 'Pen');
            ");
        }

        /// <summary>基础查询（Set 起源，SELECT 全部映射列——全行因 Id 唯一而恒不重复）。</summary>
        private IEntityQuery<UserEntity> Query()
        {
            return DbAccess.Set<UserEntity>().AsQuery();
        }

        /// <summary>部分列投影源（City, Country 重复对 ×2）：全行 DISTINCT 有真实去重效果的载体。</summary>
        private IEntityQuery<UserEntity> DuplicateSource()
        {
            return DbAccess.FromSql<UserEntity>(
                "SELECT City, Country FROM DistinctUsers UNION ALL SELECT City, Country FROM DistinctUsers");
        }

        #region 实体路径（出口矩阵：原样 / 纯排序 / 窗口 / 聚合 / keyset）

        [Fact]
        public async Task Entity_Distinct_NoState_DedupesRows_SourceUnaffected()
        {
            var source = DuplicateSource();
            var deduped = source.Distinct();

            // 源 16 行（8 行 ×2），DISTINCT 后 4 个唯一城市对；复制式派生：源查询执行两次均为 16 行
            Assert.Equal(16, (await source.ToListAsync()).Count);
            var rows = await deduped.ToListAsync();
            Assert.Equal(4, rows.Count);
            Assert.Equal(new[] { "Beijing", "London", "Paris", "Shanghai" }, rows.Select(r => r.City).OrderBy(c => c));
            Assert.Equal(16, (await source.ToListAsync()).Count);
        }

        [Fact]
        public async Task Entity_Distinct_WithOrdering_DedupThenSort()
        {
            // SELECT DISTINCT * FROM (查询) 别名 ORDER BY …：DISTINCT 层以 * 暴露全列，外层排序引用合法
            var rows = await DuplicateSource()
                .Distinct()
                .OrderBy(u => u.City)
                .ThenBy(u => u.Country)
                .ToListAsync();

            Assert.Equal(4, rows.Count);
            Assert.Equal(new[] { "Beijing", "London", "Paris", "Shanghai" }, rows.Select(r => r.City));
        }

        [Fact]
        public async Task Entity_Distinct_ThenWindow_DedupesBeforePaging()
        {
            // 链序唯一性（守卫后唯一合法顺序 先 Distinct 后 Skip/Take）：语义 = 去重后的稳定页——
            // OFFSET 作用于去重后行集（4 行），若误作先取页后去重，offset 将作用于 16 行
            var page = await DuplicateSource()
                .Distinct()
                .OrderBy(u => u.City)
                .ThenBy(u => u.Country)
                .Skip(1)
                .Take(2)
                .ToListAsync();

            // 去重后排序：Beijing, London, Paris, Shanghai；窗口 [1,3) = London, Paris
            Assert.Equal(new[] { "London", "Paris" }, page.Select(r => r.City));
        }

        [Fact]
        public async Task Entity_Distinct_Count_MatchesDistinctRows()
        {
            // 聚合子查询包裹：SELECT COUNT(*) FROM (SELECT DISTINCT …) 别名，与 EF Core Distinct().Count() 一致
            Assert.Equal(16, await DuplicateSource().CountAsync());
            Assert.Equal(4, await DuplicateSource().Distinct().CountAsync());
        }

        [Fact]
        public async Task Entity_Distinct_WindowCount_DistinctAppliesToWindowedRows()
        {
            // 窗口态 DISTINCT 作用于窗口内行集：窗口 [1,3) 内 2 行去重后仍 2 行
            var count = await DuplicateSource()
                .Distinct()
                .OrderBy(u => u.City)
                .ThenBy(u => u.Country)
                .Skip(1)
                .Take(2)
                .CountAsync();

            Assert.Equal(2, count);
        }

        [Fact]
        public async Task Entity_Distinct_Keyset_PaginatesDedupedRows()
        {
            // Keyset + Distinct：先去重再键集定位（重复行会虚增 OFFSET 行数导致翻页漂移）
            var query = DuplicateSource()
                .OrderBy(u => u.City)
                .ThenBy(u => u.Country)
                .Distinct();

            var firstPage = await query.KeysetAfterAsync(null, 2);
            Assert.Equal(new[] { "Beijing", "London" }, firstPage.Select(r => r.City));

            var secondPage = await query.KeysetAfterAsync(firstPage[1], 2);
            Assert.Equal(new[] { "Paris", "Shanghai" }, secondPage.Select(r => r.City));
        }

        [Fact]
        public async Task Entity_Distinct_Include_NavigationsLoadOnDedupedParents()
        {
            // Include + Distinct：全行重复源（含 Id），父查询去重后导航装配照常（IN 键取自父行键列，键仍唯一）
            var users = await DbAccess.FromSql<UserEntity>(
                    "SELECT Id, Name, City, Country, Amount FROM DistinctUsers UNION ALL SELECT Id, Name, City, Country, Amount FROM DistinctUsers")
                .Include(u => u.Orders)
                .Distinct()
                .ToListAsync();

            // 16 行去重为 8 个父实体，Alice（Id=1）的集合导航正常装配
            Assert.Equal(8, users.Count);
            Assert.Equal(1, users.Count(u => u.Name == "Alice"));
            var alice = users.Single(u => u.Name == "Alice");
            Assert.Equal(2, alice.Orders.Count);
        }

        [Fact]
        public async Task Entity_Distinct_RepeatedCalls_Idempotent()
        {
            // 幂等：重复调用返回同态实例，不叠加
            var once = await DuplicateSource().Distinct().ToListAsync();
            var twice = await DuplicateSource().Distinct().Distinct().ToListAsync();

            Assert.Equal(once.Count, twice.Count);
            Assert.Equal(4, twice.Count);
        }

        [Fact]
        public void Entity_Guard_WindowThenDistinct_Throws()
        {
            // 消歧守卫：窗口态后调 Distinct 抛，文案指路唯一合法顺序
            var ex = Assert.Throws<InvalidOperationException>(() => Query()
                .OrderBy(u => u.City)
                .Skip(1)
                .Take(2)
                .Distinct());

            Assert.Contains("先 Distinct 后 Skip/Take", ex.Message);
        }

        #endregion

        #region 投影路径（列集锚定分叉：Select 前 = 源行集 / Select 后 = 投影列集）

        [Fact]
        public async Task Projection_AfterSelect_DistinctOnProjectionColumns()
        {
            // Select 之后调用（列集 = Select 项）：外层裁剪前缀 SELECT DISTINCT 投影列组——
            // 8 行源投影为 4 个唯一城市对（Shanghai×3、Beijing×3 折叠）
            var rows = await Query()
                .Select(u => new { u.City, u.Country })
                .Distinct()
                .ToListAsync();

            Assert.Equal(4, rows.Count);
            Assert.Equal(new[] { "Beijing", "London", "Paris", "Shanghai" }, rows.Select(r => r.City).OrderBy(c => c));
        }

        [Fact]
        public async Task Projection_BeforeSelect_DistinctOnSourceColumns()
        {
            // Select 之前调用（列集 = 全列）：源查询 DISTINCT 化——源全行因 Id 唯一恒不重复，
            // 去重后投影不再折叠（8 行）——与 Select 后调用（4 行）对照证明列集锚定分叉
            var rows = await Query()
                .Distinct()
                .Select(u => new { u.City, u.Country })
                .ToListAsync();

            Assert.Equal(8, rows.Count);
        }

        [Fact]
        public async Task Projection_BeforeSelect_Window_DedupThenPageThenProject()
        {
            // Select 之前的 DISTINCT + 窗口：DISTINCT 进窗口内层（全列去重 → 取页 → 投影）
            var rows = await DuplicateSource()
                .Distinct()
                .OrderBy(u => u.City)
                .ThenBy(u => u.Country)
                .Skip(1)
                .Take(2)
                .Select(u => new { u.City, u.Country })
                .ToListAsync();

            Assert.Equal(new[] { "London", "Paris" }, rows.Select(r => r.City));
        }

        [Fact]
        public async Task Projection_AfterSelect_DistinctWithOrdering_SortedUniquePairs()
        {
            // DISTINCT + 排序：排序列（City, Country）均在投影列集内，合法且折叠后有序
            var rows = await Query()
                .OrderBy(u => u.City)
                .ThenBy(u => u.Country)
                .Select(u => new { u.City, u.Country })
                .Distinct()
                .ToListAsync();

            Assert.Equal(new[] { "Beijing", "London", "Paris", "Shanghai" }, rows.Select(r => r.City));
        }

        [Fact]
        public void Projection_Guard_WindowThenDistinct_Throws()
        {
            // 消歧守卫（投影路径）：窗口态后调 Distinct 抛，文案指路
            var ex = Assert.Throws<InvalidOperationException>(() => Query()
                .OrderBy(u => u.City)
                .Skip(1)
                .Take(2)
                .Select(u => u.City)
                .Distinct());

            Assert.Contains("先 Distinct 后 Skip/Take", ex.Message);
        }

        [Fact]
        public async Task Projection_Distinct_OrderByNonProjectedColumn_NoFrameworkGuard()
        {
            // DISTINCT 下外层排序引用未投影列：框架不守卫（设计 §5），合法性交数据库裁定——
            // SQLite 容忍该形态（按派生表列排序执行）；更严格的方言（如 SQL Server）由数据库报错
            var rows = await Query()
                .OrderBy(u => u.Name)
                .Select(u => u.City)
                .Distinct()
                .ToListAsync();

            Assert.Equal(4, rows.Count);
            Assert.Equal(new[] { "Beijing", "London", "Paris", "Shanghai" }, rows.Distinct().OrderBy(c => c));
        }

        [Fact]
        public async Task Projection_Distinct_Immutability_AndIdempotent()
        {
            var projection = Query().Select(u => u.City);
            var deduped = projection.Distinct();

            Assert.Equal(8, (await projection.ToListAsync()).Count);
            Assert.Equal(4, (await deduped.ToListAsync()).Count);

            // 幂等：重复调用同态
            var reduped = deduped.Distinct();
            Assert.Equal(4, (await reduped.ToListAsync()).Count);
            Assert.Equal(8, (await projection.ToListAsync()).Count);
        }

        #endregion

        #region 分组路径（外层裁剪前缀；窗口态豁免守卫）

        [Fact]
        public async Task Group_AfterSelect_PureAggregateDistinct_FoldsDuplicateRows()
        {
            // 纯聚合投影（只选聚合、不选键列）裁剪后行可重复：City 分组计数 (3,3,1,1) → DISTINCT 折叠为 (3,1)
            var rows = await Query()
                .GroupBy(u => u.City)
                .Select(g => new { Cnt = g.Count() })
                .Distinct()
                .ToListAsync();

            Assert.Equal(2, rows.Count);
            Assert.Equal(1, rows.Count(r => r.Cnt == 3));
            Assert.Equal(1, rows.Count(r => r.Cnt == 1));

            // 对照：无 DISTINCT 时 4 行（3,3,1,1）
            var unfolded = await Query()
                .GroupBy(u => u.City)
                .Select(g => new { Cnt = g.Count() })
                .ToListAsync();
            Assert.Equal(4, unfolded.Count);
        }

        [Fact]
        public async Task Group_AfterSelect_WithKeyDistinct_NoOpRedundant()
        {
            // 投影含键列：键列在分组 SELECT 中恒唯一，DISTINCT 退化为无害冗余（语义恒正确，行数不变）
            var rows = await Query()
                .GroupBy(u => u.City)
                .Select(g => new { City = g.Key, Cnt = g.Count() })
                .Distinct()
                .ToListAsync();

            Assert.Equal(4, rows.Count);
            Assert.Equal(new[] { "Beijing", "London", "Paris", "Shanghai" }, rows.Select(r => r.City).OrderBy(c => c));
        }

        [Fact]
        public async Task Group_WindowThenDistinct_ExemptFromGuard()
        {
            // 分组路径豁免窗口守卫（设计 §4.1）：键列在分组层恒唯一，DISTINCT 只有组页后的裁剪外层才有真实折叠作用，
            // 位置天然唯一（窗口外层，先取组页后去重）——窗口态调用合法
            var rows = await Query()
                .GroupBy(u => u.City)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key)
                .Skip(1)
                .Take(2)
                .Select(g => new { City = g.Key, Cnt = g.Count() })
                .Distinct()
                .ToListAsync();

            // 组序（Count DESC, City ASC）：Beijing(3), Shanghai(3), London(1), Paris(1)；窗口 [1,3) = Shanghai, London
            Assert.Equal(2, rows.Count);
            Assert.Equal(new[] { "Shanghai", "London" }, rows.Select(r => r.City));
        }

        [Fact]
        public async Task Group_BeforeGroupBy_DistinctAnchorsToClientRowset()
        {
            // Distinct 在 GroupBy 之前调用（调用位置不敏感，§2）：锚定裁剪后的客户端行集而非源行集——
            // 源行不去重（分组计数不受影响），distinct 状态经 GroupBy 传入落到裁剪外层前缀
            var rows = await Query()
                .Distinct()
                .GroupBy(u => u.City)
                .Select(g => new { Cnt = g.Count() })
                .Distinct()
                .ToListAsync();

            // 与「只在 Select 后 Distinct」等效（3,3,1,1 → 3,1）
            Assert.Equal(2, rows.Count);
            Assert.Equal(1, rows.Count(r => r.Cnt == 3));
            Assert.Equal(1, rows.Count(r => r.Cnt == 1));
        }

        [Fact]
        public async Task Group_BeforeGroupBy_CountAsync_StateEffective()
        {
            // Distinct 在 GroupBy 之前 + 组数终结：分组层每键一行，组数不受影响（语义空转但状态真实生效于 SQL）
            Assert.Equal(3, await Query().GroupBy(u => u.Country).CountAsync());
            Assert.Equal(3, await Query().Distinct().GroupBy(u => u.Country).CountAsync());
        }

        #endregion

        #region SQL 形态快照（包裹产物与方言组合）

        [Fact]
        public void WrapDistinctAllColumns_Shape_AliasAndIndent()
        {
            // 全列 DISTINCT 包裹形态：SELECT DISTINCT * FROM (内层) 别名——别名带随机段、无 AS（Oracle 派生表别名规则同满足）、内层逐行缩进
            var sql = EntityQuerySqlHelpers.WrapDistinctAllColumns("SELECT *\nFROM Users\nWHERE Age > 18");

            Assert.Matches(@"(?m)^SELECT DISTINCT \* FROM \(\r?$", sql);
            Assert.Matches(@"(?m)^    SELECT \*\r?$", sql);
            Assert.Matches(@"(?m)^    FROM Users\r?$", sql);
            Assert.Matches(@"(?m)^\) d_[A-Za-z0-9]+\r?$", sql);
            Assert.DoesNotContain(" AS ", sql);
        }

        [Fact]
        public void OracleWindowSqlBuilder_OverDistinctLayer_ComposesLegalForm()
        {
            // Oracle 12c OFFSET/FETCH 包裹 DISTINCT 内层（… FROM (SELECT DISTINCT …) 别名 … OFFSET … FETCH …）
            var distinctLayer = EntityQuerySqlHelpers.WrapDistinctAllColumns("SELECT * FROM Users");
            var serverInfo = new DbServerInfo { ServerVersion = "19.0.0", MajorVersion = 19 };

            var sql = OracleWindowSqlBuilder.Instance.BuildWindowSql(distinctLayer, 5, 10, "\"Id\" ASC", serverInfo: serverInfo);

            Assert.Contains("SELECT DISTINCT * FROM (", sql);
            Assert.Contains("OFFSET 5 ROWS", sql);
            Assert.Contains("FETCH NEXT 10 ROWS ONLY", sql);
            Assert.DoesNotContain(" AS ", sql);
        }

        [Fact]
        public void SqlServerWindowSqlBuilder_OverDistinctLayer_OffsetFetchComposes()
        {
            // SQL Server 2012 OFFSET/FETCH 包裹 DISTINCT 内层：窗口必带排序的既有守卫覆盖 DISTINCT 场景（排序由调用方传入）
            var distinctLayer = EntityQuerySqlHelpers.WrapDistinctAllColumns("SELECT * FROM Users");
            var serverInfo = new DbServerInfo { ServerVersion = "14.0.1000", MajorVersion = 14 };

            var sql = SqlServerWindowSqlBuilder.Instance.BuildWindowSql(distinctLayer, 5, 10, "[Id] ASC", serverInfo: serverInfo);

            Assert.Contains("SELECT DISTINCT * FROM (", sql);
            Assert.Contains("OFFSET 5 ROWS", sql);
            Assert.Contains("FETCH NEXT 10 ROWS ONLY", sql);
        }

        [Fact]
        public void MySqlWindowSqlBuilder_OverDistinctLayer_LimitOffsetComposes()
        {
            // MySQL LIMIT/OFFSET 包裹 DISTINCT 内层
            var distinctLayer = EntityQuerySqlHelpers.WrapDistinctAllColumns("SELECT * FROM Users");

            var sql = MySqlWindowSqlBuilder.Instance.BuildWindowSql(distinctLayer, 5, 10, "`Id` ASC", appendRowOrder: false);

            Assert.Contains("SELECT DISTINCT * FROM (", sql);
            Assert.Contains("LIMIT 10 OFFSET 5", sql);
        }

        #endregion
    }
}
