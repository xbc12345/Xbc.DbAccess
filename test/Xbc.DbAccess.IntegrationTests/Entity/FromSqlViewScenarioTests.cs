using Xbc.DbAccess.Entity;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// 「复杂手写 SQL 视图 + 实体查询映射」的真库用户场景回归：JOIN/LEFT JOIN/GROUP BY/COALESCE/CASE WHEN
    /// 组成的报表视图经 CREATE VIEW 落库，FromSql 以视图为源创建实体查询，再叠加查询链方法
    /// （Where 过滤 / 排序窗口 / 聚合终结 / 投影），以及 CASE 派生列 + IN 子查询的手写复杂 SQL 直接映射。
    /// <para>报表实体为只读映射载体（视图不进 DdlGenerator 建表清单）。</para>
    /// </summary>
    public abstract class FromSqlViewScenarioTestsBase : RealDbTestBase
    {
        protected FromSqlViewScenarioTestsBase(RealDbDialect dialect) : base(dialect)
        {
        }

        protected override Type[] EntityTypes => new[] { typeof(ViewCustomer), typeof(ViewOrder) };

        private const string ViewName = "it_customer_report_view";

        /// <summary>视图报表 SQL（LEFT JOIN + GROUP BY + COALESCE + CASE，五方言通用语法）。</summary>
        private string BuildViewSql()
        {
            return $@"CREATE VIEW {Qi(ViewName)} AS
                SELECT c.{Qi("Id")} AS {Qi("CustomerId")}, c.{Qi("Name")}, c.{Qi("City")}, c.{Qi("Tier")},
                       COUNT(o.{Qi("Id")}) AS {Qi("OrderCount")},
                       COALESCE(SUM(o.{Qi("Amount")}), 0) AS {Qi("TotalAmount")},
                       CASE WHEN COUNT(o.{Qi("Id")}) > 0 THEN 1 ELSE 0 END AS {Qi("HasOrders")}
                FROM {Qi("it_view_customer")} c
                LEFT JOIN {Qi("it_view_order")} o ON o.{Qi("CustomerId")} = c.{Qi("Id")}
                GROUP BY c.{Qi("Id")}, c.{Qi("Name")}, c.{Qi("City")}, c.{Qi("Tier")}";
        }

        /// <summary>容错删视图：Oracle 无 DROP IF EXISTS，走 PL/SQL 块（SQLCODE -942 = 对象不存在）。
        /// 视图以带引号小写名创建，DROP 必须同样带引号引用（未引用名按大写解析，删除会落空并遗留对象）。</summary>
        private Task DropViewTolerantAsync()
        {
            var sql = Dialect == RealDbDialect.Oracle
                ? $"BEGIN EXECUTE IMMEDIATE 'DROP VIEW {Qi(ViewName)}'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;"
                : $"DROP VIEW IF EXISTS {Qi(ViewName)}";
            return DbAccess.ExecuteNonQueryAsync(sql);
        }

        public override async Task InitializeAsync()
        {
            await base.InitializeAsync();
            await DropViewTolerantAsync();

            await DbAccess.ExecuteNonQueryAsync(BuildViewSql());

            // 种子：3 客户（北京 2 单、上海 1 单、广州 0 单，LEFT JOIN 零订单行）
            var customers = new List<ViewCustomer>
            {
                new ViewCustomer { Name = "Acme", City = "Beijing", Tier = 3 },
                new ViewCustomer { Name = "Boreal", City = "Shanghai", Tier = 2 },
                new ViewCustomer { Name = "Cinder", City = "Guangzhou", Tier = 1 }
            };
            await new EntitySet<ViewCustomer>(DbAccess).InsertRangeAsync(customers);

            // 订单：Acme 两单 100+250，Boreal 一单 80（合计 350/80/0）
            var acmeId = customers[0].Id;
            var borealId = customers[1].Id;
            await new EntitySet<ViewOrder>(DbAccess).InsertRangeAsync(new[]
            {
                new ViewOrder { CustomerId = acmeId, Amount = 100m, Status = "Paid" },
                new ViewOrder { CustomerId = acmeId, Amount = 250m, Status = "Pending" },
                new ViewOrder { CustomerId = borealId, Amount = 80m, Status = "Paid" }
            });
        }

        public override async Task DisposeAsync()
        {
            try
            {
                await DropViewTolerantAsync();
            }
            catch
            {
                // 清理失败不影响测试结果（残留视图会在下次运行时被容错 DROP 兜底）
            }

            await base.DisposeAsync();
        }

        [SkippableFact]
        public async Task View_OrderedProjection_ReturnsReportRows()
        {
            SkipIfDialectUnavailable();

            // 视图 + 查询链：手写报表视图（过滤谓词在 SQL 内，Where 属 EntitySet 层）作为实体查询源，
            // 叠加排序与投影裁剪
            var rows = await DbAccess.FromSql<CustomerReportRow>(
                    $"SELECT * FROM {Qi(ViewName)} WHERE {Qi("TotalAmount")} > 0")
                .OrderByDescending(r => r.TotalAmount)
                .Select(r => new { r.Name, r.TotalAmount, r.OrderCount })
                .ToListAsync();

            Assert.Equal(2, rows.Count);
            Assert.Equal("Acme", rows[0].Name);
            Assert.Equal(350m, rows[0].TotalAmount);
            Assert.Equal(2L, rows[0].OrderCount);
            Assert.Equal(80m, rows[1].TotalAmount);
        }

        [SkippableFact]
        public async Task View_WindowPaging_OverReportRows()
        {
            SkipIfDialectUnavailable();

            // 视图 + 窗口分页：按报表金额排序截取（报表导出分页场景）
            var page = await DbAccess.FromSql<CustomerReportRow>($"SELECT * FROM {Qi(ViewName)}")
                .OrderBy(r => r.TotalAmount)
                .ThenBy(r => r.CustomerId)
                .Skip(1)
                .Take(2)
                .ToListAsync();

            // 全序：Cinder(0) → Boreal(80) → Acme(350)；窗口 [1,3) = Boreal, Acme
            Assert.Equal(2, page.Count);
            Assert.Equal("Boreal", page[0].Name);
            Assert.Equal(80m, page[0].TotalAmount);
            Assert.Equal("Acme", page[1].Name);
            Assert.Equal(350m, page[1].TotalAmount);

            // 窗口起点（偏移 0）为零订单行：LEFT JOIN 零订单行的报表值，COALESCE 兜底 0、CASE 兜底 0
            var zeroRow = await DbAccess.FromSql<CustomerReportRow>($"SELECT * FROM {Qi(ViewName)}")
                .OrderBy(r => r.TotalAmount)
                .ThenBy(r => r.CustomerId)
                .FirstAsync();
            Assert.Equal("Cinder", zeroRow.Name);
            Assert.Equal(0m, zeroRow.TotalAmount);
            Assert.Equal(0L, zeroRow.OrderCount);
            Assert.Equal(0, zeroRow.HasOrders);
        }

        [SkippableFact]
        public async Task View_AggregateTerminals_OverReportRows()
        {
            SkipIfDialectUnavailable();

            // 视图 + 聚合终结：报表行集的统计（对账场景）
            var query = DbAccess.FromSql<CustomerReportRow>($"SELECT * FROM {Qi(ViewName)}");

            Assert.Equal(3, await query.CountAsync());
            Assert.Equal(430m, await query.SumAsync(r => r.TotalAmount));
            Assert.Equal(3L, await query.SumAsync(r => r.OrderCount));
        }

        [SkippableFact]
        public async Task ComplexSql_CaseDerivedColumns_InSubquery_MapsToEntity()
        {
            SkipIfDialectUnavailable();

            // 手写复杂 SQL（CASE 派生列 + IN 子查询 + 比较过滤 + 手写 ORDER BY）直接作为实体查询源：
            // 「高质量订单」= 金额 >= 100 且属于 Tier >= 2 客户的订单，按状态归类并标注客户名。
            // 客户等级列名取 Tier：Oracle 将 LEVEL 列为保留字，:Level 形式的绑定变量名被拒绝（ORA-01745），
            // 其余方言无此限制，实体列名统一避开保留字。
            // 行序在 SQL 内定义，框架排序链（OrderBy）以不带引用符的列名引用派生表列，JOIN 源存在跨表同名列（Id）时产生歧义（SQLite 报错），
            // 手写多表 SQL 的行序应写进 SQL 或为源列取唯一别名
            var sql = $@"SELECT o.{Qi("Id")}, o.{Qi("Amount")},
                                CASE WHEN o.{Qi("Status")} = 'Paid' THEN 1 ELSE 0 END AS {Qi("IsPaid")},
                                c.{Qi("Name")} AS {Qi("CustomerName")}
                         FROM {Qi("it_view_order")} o
                         JOIN {Qi("it_view_customer")} c ON c.{Qi("Id")} = o.{Qi("CustomerId")}
                         WHERE o.{Qi("Id")} IN (SELECT {Qi("Id")} FROM {Qi("it_view_order")} WHERE {Qi("Amount")} >= 100)
                           AND c.{Qi("Tier")} >= 2
                         ORDER BY o.{Qi("Id")}";

            var rows = await DbAccess.FromSql<ComplexOrderRow>(sql).ToListAsync();

            // 命中：Acme 的两单（100 Paid、250 Pending，均满足金额 >= 100）；Boreal(Tier=2) 的 80 单金额不满足、Cinder(Tier=1) 被等级过滤
            Assert.Equal(2, rows.Count);
            Assert.Equal(100m, rows[0].Amount);
            Assert.Equal(1, rows[0].IsPaid);
            Assert.Equal(250m, rows[1].Amount);
            Assert.Equal(0, rows[1].IsPaid);
            Assert.All(rows, r => Assert.Equal("Acme", r.CustomerName));
        }

        #region 测试实体

        /// <summary>视图场景客户实体（本测试类专属，表名 it_view_customer）。</summary>
        [Table("it_view_customer")]
        public class ViewCustomer
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; }

            public string City { get; set; }

            public int Tier { get; set; }
        }

        /// <summary>视图场景订单实体（本测试类专属，表名 it_view_order）。</summary>
        [Table("it_view_order")]
        public class ViewOrder
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public int CustomerId { get; set; }

            public decimal Amount { get; set; }

            public string Status { get; set; }
        }

        /// <summary>报表视图的实体映射载体（视图名即表名；只读，不进 DdlGenerator 建表清单）。</summary>
        [Table("it_customer_report_view")]
        public class CustomerReportRow
        {
            public long CustomerId { get; set; }

            public string Name { get; set; }

            public string City { get; set; }

            public int Tier { get; set; }

            public long OrderCount { get; set; }

            public decimal TotalAmount { get; set; }

            /// <summary>CASE 派生列（1/0 整型，跨方言统一映射为 int）。</summary>
            public int HasOrders { get; set; }
        }

        /// <summary>手写复杂 SQL 的实体映射载体（别名列名匹配）。</summary>
        public class ComplexOrderRow
        {
            public int Id { get; set; }

            public decimal Amount { get; set; }

            public int IsPaid { get; set; }

            public string CustomerName { get; set; }
        }

        #endregion
    }

    /// <summary>视图场景的 PostgreSQL 真库用例。</summary>
    public class PgSqlFromSqlViewScenarioTests : FromSqlViewScenarioTestsBase
    {
        public PgSqlFromSqlViewScenarioTests() : base(PgSql)
        {
        }
    }

    /// <summary>视图场景的 SQL Server 真库用例。</summary>
    public class SqlServerFromSqlViewScenarioTests : FromSqlViewScenarioTestsBase
    {
        public SqlServerFromSqlViewScenarioTests() : base(RealDbDialect.SqlServer)
        {
        }
    }

    /// <summary>视图场景的 MySQL 真库用例。</summary>
    public class MySqlFromSqlViewScenarioTests : FromSqlViewScenarioTestsBase
    {
        public MySqlFromSqlViewScenarioTests() : base(RealDbDialect.MySql)
        {
        }
    }

    /// <summary>视图场景的 Oracle 真库用例。</summary>
    public class OracleFromSqlViewScenarioTests : FromSqlViewScenarioTestsBase
    {
        public OracleFromSqlViewScenarioTests() : base(RealDbDialect.Oracle)
        {
        }
    }

    /// <summary>视图场景的 SQLite 真库用例（本地文件数据库，恒可用）。</summary>
    public class SqliteFromSqlViewScenarioTests : FromSqlViewScenarioTestsBase
    {
        public SqliteFromSqlViewScenarioTests() : base(RealDbDialect.Sqlite)
        {
        }
    }
}
