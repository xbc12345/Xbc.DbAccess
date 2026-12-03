using Xbc.DbAccess.Entity;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// EntitySet.Where 谓词的真库回归（查询链方法中唯一未获集成覆盖的一项）：
    /// LIKE 模糊匹配的字面通配符转义（值中的 % 与 _ 不当通配符解释）、集合 Contains（IN）、
    /// 空集合边界（恒假）、NULL 比较（IS NULL / IS NOT NULL）、bool 列直接作谓词、枚举列比较。
    /// <para>大小写敏感性方言差异大（SQLite LIKE 恒不区分、Pg LIKE 区分、MySQL/SqlServer 取决于 collation），
    /// 故匹配模式选取不同字母开头，不做大小写断言。</para>
    /// </summary>
    public abstract class WherePredicateScenarioTestsBase : RealDbTestBase
    {
        protected WherePredicateScenarioTestsBase(RealDbDialect dialect) : base(dialect)
        {
        }

        protected override Type[] EntityTypes => new[] { typeof(PredicateRow) };

        private EntitySet<PredicateRow> Rows => new EntitySet<PredicateRow>(DbAccess);

        public override async Task InitializeAsync()
        {
            await base.InitializeAsync();

            await Rows.InsertRangeAsync(new[]
            {
                new PredicateRow { Code = "alpha_100", Label = "rate 50%", Score = 10, State = RowState.Open, IsActive = true, Note = "first" },
                new PredicateRow { Code = "alpha_200", Label = "rate 75%", Score = 20, State = RowState.Open, IsActive = true, Note = null },
                new PredicateRow { Code = "beta_300", Label = "plain", Score = 30, State = RowState.Closed, IsActive = false, Note = "third" },
                new PredicateRow { Code = "gamma_400", Label = "100% raw", Score = 40, State = RowState.Closed, IsActive = true, Note = null }
            });
        }

        [SkippableFact]
        public async Task Contains_LiteralWildcardChars_AreEscaped()
        {
            SkipIfDialectUnavailable();

            // LIKE 字面转义：数据里的 % 与 _ 是普通字符，不当作通配符，
            // Contains("%") 命中含字面 % 的三行（rate 50% / rate 75% / 100% raw），
            // 若 % 未转义（任意串），将命中全部 4 行
            var rows = await Rows.Where(r => r.Label.Contains("%")).ToListAsync();
            Assert.Equal(3, rows.Count);
            Assert.All(rows, r => Assert.Contains("%", r.Label));

            // 字面下划线：Contains("_1") 只命中 alpha_100（若 _ 未转义会额外匹配 alpha_200 等任意单字符位）
            var underscore = await Rows.Where(r => r.Code.Contains("_1")).ToListAsync();
            Assert.Single(underscore);
            Assert.Equal("alpha_100", underscore[0].Code);
        }

        [SkippableFact]
        public async Task StartsWith_EndsWith_AreEscaped()
        {
            SkipIfDialectUnavailable();

            // 前缀匹配：StartsWith("alpha") 命中 alpha_100 / alpha_200
            var starts = await Rows.Where(r => r.Code.StartsWith("alpha")).ToListAsync();
            Assert.Equal(2, starts.Count);

            // 后缀含字面 %：EndsWith("%") 命中两行（rate 50% / rate 75%；"100% raw" 以 raw 结尾不命中；
            // 若 % 未转义则退化为任意串结尾，命中更多）
            var ends = await Rows.Where(r => r.Label.EndsWith("%")).ToListAsync();
            Assert.Equal(2, ends.Count);
            Assert.All(ends, r => Assert.EndsWith("%", r.Label));
        }

        [SkippableFact]
        public async Task InCollection_NonEmptyAndEmpty()
        {
            SkipIfDialectUnavailable();

            // 集合 Contains（IN）：非空集合精确命中
            var ids = (await Rows.AsQuery().ToListAsync()).Select(r => r.Id).Take(2).ToArray();
            var hit = await Rows.Where(r => ids.Contains(r.Id)).ToListAsync();
            Assert.Equal(2, hit.Count);
            Assert.All(hit, r => Assert.Contains(r.Id, ids));

            // 空集合（IN ()）：框架显式守卫拒绝，翻译期即抛异常，不生成恒假 SQL（用户需先检查集合非空）
            Assert.Throws<InvalidOperationException>(() => Rows.Where(r => Array.Empty<int>().Contains(r.Id)));
        }

        [SkippableFact]
        public async Task NullComparison_IsNullAndIsNotNull()
        {
            SkipIfDialectUnavailable();

            // NULL 比较翻译为 IS NULL / IS NOT NULL（SQL 三值逻辑下 = null 恒未知，框架必须翻译为 IS 语义）
            var nullRows = await Rows.Where(r => r.Note == null).ToListAsync();
            Assert.Equal(2, nullRows.Count);
            Assert.All(nullRows, r => Assert.Null(r.Note));

            var notNullRows = await Rows.Where(r => r.Note != null).ToListAsync();
            Assert.Equal(2, notNullRows.Count);
            Assert.All(notNullRows, r => Assert.NotNull(r.Note));
        }

        [SkippableFact]
        public async Task BoolColumn_DirectPredicate()
        {
            SkipIfDialectUnavailable();

            // bool 列直接作谓词（不比较 true 常量）→ IS TRUE / = @true 的方言形态，语义一致
            var active = await Rows.Where(r => r.IsActive).ToListAsync();
            Assert.Equal(3, active.Count);
            Assert.All(active, r => Assert.True(r.IsActive));

            var inactive = await Rows.Where(r => !r.IsActive).ToListAsync();
            Assert.Single(inactive);
            Assert.Equal("beta_300", inactive[0].Code);
        }

        [SkippableFact]
        public async Task EnumColumn_ComparisonPredicate()
        {
            SkipIfDialectUnavailable();

            // 枚举列比较：枚举值参数化为存储值（int）参与 WHERE
            var open = await Rows.Where(r => r.State == RowState.Open).ToListAsync();
            Assert.Equal(2, open.Count);
            Assert.All(open, r => Assert.Equal(RowState.Open, r.State));

            var closedHigh = await Rows.Where(r => r.State == RowState.Closed && r.Score >= 40).ToListAsync();
            Assert.Single(closedHigh);
            Assert.Equal("gamma_400", closedHigh[0].Code);
        }

        #region 测试实体

        /// <summary>谓词场景行状态枚举。</summary>
        public enum RowState
        {
            Open = 1,
            Closed = 2
        }

        /// <summary>谓词场景实体（本测试类专属，表名 it_predicate_row）。</summary>
        [Table("it_predicate_row")]
        public class PredicateRow
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Code { get; set; }

            public string Label { get; set; }

            public int Score { get; set; }

            public RowState State { get; set; }

            public bool IsActive { get; set; }

            public string Note { get; set; }
        }

        #endregion
    }

    /// <summary>谓词场景的 PostgreSQL 真库用例。</summary>
    public class PgSqlWherePredicateScenarioTests : WherePredicateScenarioTestsBase
    {
        public PgSqlWherePredicateScenarioTests() : base(PgSql)
        {
        }
    }

    /// <summary>谓词场景的 SQL Server 真库用例。</summary>
    public class SqlServerWherePredicateScenarioTests : WherePredicateScenarioTestsBase
    {
        public SqlServerWherePredicateScenarioTests() : base(RealDbDialect.SqlServer)
        {
        }
    }

    /// <summary>谓词场景的 MySQL 真库用例。</summary>
    public class MySqlWherePredicateScenarioTests : WherePredicateScenarioTestsBase
    {
        public MySqlWherePredicateScenarioTests() : base(RealDbDialect.MySql)
        {
        }
    }

    /// <summary>谓词场景的 Oracle 真库用例。</summary>
    public class OracleWherePredicateScenarioTests : WherePredicateScenarioTestsBase
    {
        public OracleWherePredicateScenarioTests() : base(RealDbDialect.Oracle)
        {
        }
    }

    /// <summary>谓词场景的 SQLite 真库用例（本地文件数据库，恒可用）。</summary>
    public class SqliteWherePredicateScenarioTests : WherePredicateScenarioTestsBase
    {
        public SqliteWherePredicateScenarioTests() : base(RealDbDialect.Sqlite)
        {
        }
    }
}
