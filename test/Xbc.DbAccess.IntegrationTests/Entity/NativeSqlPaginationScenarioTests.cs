using Xbc.DbAccess.Entity;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// 原生 SQL 分页扩展（ExecuteReaderWithPaginationAsync / ExecuteDataSetWithPaginationAsync）的真库回归：
    /// 该扩展直接消费方言窗口构建器并携带服务器版本信息（SQL Server OFFSET/FETCH vs ROW_NUMBER 兼容包裹、
    /// Oracle ROWNUM 三层嵌套），是方言差异最大却从未上过真库的公开分页入口。
    /// <para>覆盖：指定页返回正确行集、
    /// 尾部不满页、参数化过滤后分页、DataSet 形态、低版本兼容路径在新版真库上可执行。</para>
    /// </summary>
    public abstract class NativeSqlPaginationScenarioTestsBase : RealDbTestBase
    {
        protected NativeSqlPaginationScenarioTestsBase(RealDbDialect dialect) : base(dialect)
        {
        }

        protected override Type[] EntityTypes => new[] { typeof(PageProbe) };

        /// <summary>排序列的方言引用形式（orderBy 为直接拼接，按方言精确大小写引用）。</summary>
        private string OrderByAmount => Qi("Amount");

        private string ProbeTable => Qi("it_page_probe");

        private async Task SeedEightRowsAsync()
        {
            var rows = new List<PageProbe>();
            for (var i = 1; i <= 8; i++)
                rows.Add(new PageProbe { Name = $"P{i:00}", Amount = i * 10 });

            await new EntitySet<PageProbe>(DbAccess).InsertRangeAsync(rows);
        }

        [SkippableFact]
        public async Task ReaderWithPagination_ReturnsRequestedPage()
        {
            SkipIfDialectUnavailable();
            await SeedEightRowsAsync();

            // 第 2 页（每页 3 行）：排序后第 4-6 行（Amount 40/50/60）
            await using var reader = await DbAccess.ExecuteReaderWithPaginationAsync(
                $"SELECT {Qi("Name")}, {Qi("Amount")} FROM {ProbeTable}", 2, 3, OrderByAmount);

            var amounts = new List<int>();
            while (await reader.ReadAsync())
                amounts.Add(reader.GetInt32(1));

            Assert.Equal(new[] { 40, 50, 60 }, amounts);
        }

        [SkippableFact]
        public async Task DataSetWithPagination_ReturnsRequestedPage()
        {
            SkipIfDialectUnavailable();
            // DataSet 系分页依赖 adapter.Fill 语义，SQLite（Microsoft.Data.Sqlite）无 DbDataAdapter 显式不支持
            Skip.If(Dialect == RealDbDialect.Sqlite, "SQLite（Microsoft.Data.Sqlite）不提供 DbDataAdapter，DataSet 系入口不支持。");
            await SeedEightRowsAsync();

            // DataSet 形态：同一窗口 SQL 经 DataTable 承载
            var dataSet = await DbAccess.ExecuteDataSetWithPaginationAsync(
                $"SELECT {Qi("Name")}, {Qi("Amount")} FROM {ProbeTable}", 2, 3, OrderByAmount);

            Assert.Single(dataSet.Tables);
            Assert.Equal(3, dataSet.Tables[0].Rows.Count);
            Assert.Equal("P04", dataSet.Tables[0].Rows[0]["Name"]);
            Assert.Equal(60, Convert.ToInt32(dataSet.Tables[0].Rows[2]["Amount"]));
        }

        [SkippableFact]
        public async Task Pagination_LastPage_ReturnsRemainingRows()
        {
            SkipIfDialectUnavailable();
            Skip.If(Dialect == RealDbDialect.Sqlite, "SQLite（Microsoft.Data.Sqlite）不提供 DbDataAdapter，DataSet 系入口不支持。");
            await SeedEightRowsAsync();

            // 第 3 页（每页 3 行）：仅剩 2 行，窗口不越界返回尾部行集
            var dataSet = await DbAccess.ExecuteDataSetWithPaginationAsync(
                $"SELECT {Qi("Name")}, {Qi("Amount")} FROM {ProbeTable}", 3, 3, OrderByAmount);

            Assert.Equal(2, dataSet.Tables[0].Rows.Count);
            Assert.Equal(70, Convert.ToInt32(dataSet.Tables[0].Rows[0]["Amount"]));
            Assert.Equal(80, Convert.ToInt32(dataSet.Tables[0].Rows[1]["Amount"]));
        }

        [SkippableFact]
        public async Task Pagination_ParameterizedFilter_PaginatesFilteredRows()
        {
            SkipIfDialectUnavailable();
            Skip.If(Dialect == RealDbDialect.Sqlite, "SQLite（Microsoft.Data.Sqlite）不提供 DbDataAdapter，DataSet 系入口不支持。");
            await SeedEightRowsAsync();

            // 参数化过滤 + 分页组合：过滤后 4 行（Amount >= 50），第 2 页（每页 3 行）= 80 单行
            var dataSet = await DbAccess.ExecuteDataSetWithPaginationAsync(
                $"SELECT {Qi("Name")}, {Qi("Amount")} FROM {ProbeTable} WHERE {Qi("Amount")} >= {P("min")}",
                2, 3, OrderByAmount,
                new { min = 50 });

            Assert.Single(dataSet.Tables[0].Rows);
            Assert.Equal(80, Convert.ToInt32(dataSet.Tables[0].Rows[0]["Amount"]));
        }

        [SkippableFact]
        public async Task Pagination_UnknownServerVersion_CompatSql_ExecutesOnNewServer()
        {
            SkipIfDialectUnavailable();
            // 兼容路径仅存在于版本分支部方言：SQL Server（ROW_NUMBER 包裹）、Oracle（ROWNUM 三层嵌套）
            Skip.IfNot(Dialect is RealDbDialect.SqlServer or RealDbDialect.Oracle,
                $"{Dialect} 的窗口 SQL 与服务器版本无关，无兼容路径。");

            // 版本探测固定返回 MajorVersion == 0：窗口构建器必走兼容形态，在新版真库上验证兼容 SQL 的可执行性与结果正确性
            using var legacyDbAccess = CreateLegacyVersionDbAccess();
            await SeedEightRowsAsync();

            var page = await legacyDbAccess.ExecuteDataSetWithPaginationAsync(
                $"SELECT {Qi("Name")}, {Qi("Amount")} FROM {ProbeTable}", 2, 3, OrderByAmount);

            Assert.Equal(3, page.Tables[0].Rows.Count);
            Assert.Equal(40, Convert.ToInt32(page.Tables[0].Rows[0]["Amount"]));
            Assert.Equal(60, Convert.ToInt32(page.Tables[0].Rows[2]["Amount"]));
        }

        #region 测试实体

        /// <summary>原生分页场景探针实体（本测试类专属，表名 it_page_probe）。</summary>
        [Table("it_page_probe")]
        public class PageProbe
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; }

            public int Amount { get; set; }
        }

        #endregion
    }

    /// <summary>原生分页场景的 PostgreSQL 真库用例。</summary>
    public class PgSqlNativeSqlPaginationScenarioTests : NativeSqlPaginationScenarioTestsBase
    {
        public PgSqlNativeSqlPaginationScenarioTests() : base(PgSql)
        {
        }
    }

    /// <summary>原生分页场景的 SQL Server 真库用例。</summary>
    public class SqlServerNativeSqlPaginationScenarioTests : NativeSqlPaginationScenarioTestsBase
    {
        public SqlServerNativeSqlPaginationScenarioTests() : base(RealDbDialect.SqlServer)
        {
        }
    }

    /// <summary>原生分页场景的 MySQL 真库用例。</summary>
    public class MySqlNativeSqlPaginationScenarioTests : NativeSqlPaginationScenarioTestsBase
    {
        public MySqlNativeSqlPaginationScenarioTests() : base(RealDbDialect.MySql)
        {
        }
    }

    /// <summary>原生分页场景的 Oracle 真库用例。</summary>
    public class OracleNativeSqlPaginationScenarioTests : NativeSqlPaginationScenarioTestsBase
    {
        public OracleNativeSqlPaginationScenarioTests() : base(RealDbDialect.Oracle)
        {
        }
    }

    /// <summary>原生分页场景的 SQLite 真库用例（本地文件数据库，恒可用）。</summary>
    public class SqliteNativeSqlPaginationScenarioTests : NativeSqlPaginationScenarioTestsBase
    {
        public SqliteNativeSqlPaginationScenarioTests() : base(RealDbDialect.Sqlite)
        {
        }
    }
}
