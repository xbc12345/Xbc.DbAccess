using System.Data.Common;
using System.Linq.Expressions;
using Xbc.DbAccess.Entity;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// 查询双起源（13 号设计第一步）的单元测试：TableRef 结构化单表起源的直连组装形态
    /// （WHERE 片段合并括号规则、参数展平顺序、直连 SELECT 与构建点 BuildSelectSql 产物一致性基准、
    /// DISTINCT 直连前缀、选择表达式替换、追加片段并排、分组层直连）与双起源结果集等价不变量
    /// （Set 起源与等价 FromSql 起源在实体/排序/窗口/聚合/keyset/投影/分组/去重各执行路径的结果集与行序一致）。
    /// </summary>
    public class TableRefOriginTests : EntityTestBase
    {
        #region 测试实体

        [XbcDbEntity.Table("OriginUsers")]
        public class UserEntity
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; } = string.Empty;

            public int Age { get; set; }
        }

        #endregion

        protected override async Task InitializeDatabaseAsync()
        {
            await DbAccess.ExecuteNonQueryAsync(@"
                CREATE TABLE OriginUsers (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Age INTEGER NOT NULL
                );
                INSERT INTO OriginUsers (Name, Age) VALUES ('Alice', 25);
                INSERT INTO OriginUsers (Name, Age) VALUES ('Bob', 30);
                INSERT INTO OriginUsers (Name, Age) VALUES ('Cara', 35);
                INSERT INTO OriginUsers (Name, Age) VALUES ('Dave', 40);
            ");
        }

        /// <summary>构造携带指定片段的测试起源（表名与列清单经实体元数据按方言产出）。</summary>
        private TableRef BuildTableRef(params (string Fragment, DbParameter[] Parameters)[] fragments)
        {
            var dialect = DbAccess.ProviderFactory.SqlDialect;
            var metadata = EntityMetadataCache.GetMetadata(typeof(UserEntity));
            return new TableRef(
                dialect.QuoteTableName(metadata.Schema, metadata.TableName),
                metadata.GetQuotedColumnNames(dialect),
                new List<(string Fragment, DbParameter[] Parameters)>(fragments));
        }

        #region TableRef 直连组装形态

        [Fact]
        public void MergeWhereClause_NoFragments_ReturnsNull()
        {
            // 无片段（AsQuery 起源）：无 WHERE 子句
            Assert.Null(BuildTableRef().MergeWhereClause());
        }

        [Fact]
        public void MergeWhereClause_SingleFragment_BareForm()
        {
            // 单片段常态形态不变（与构建点 BuildSelectSql 的 WHERE 形态一致）
            var merged = BuildTableRef(("\"Age\" > @p0", Array.Empty<DbParameter>())).MergeWhereClause();
            Assert.Equal("\"Age\" > @p0", merged);
        }

        [Fact]
        public void MergeWhereClause_MultipleFragments_EachParenthesized()
        {
            // 多片段各自括号包裹后 AND 连接（翻译器产物不自带顶层括号，直接拼接会破坏 AND/OR 优先级）
            var merged = BuildTableRef(
                ("\"Age\" > 18", Array.Empty<DbParameter>()),
                ("\"Name\" = 'x' OR \"Name\" = 'y'", Array.Empty<DbParameter>())).MergeWhereClause();
            Assert.Equal("(\"Age\" > 18) AND (\"Name\" = 'x' OR \"Name\" = 'y')", merged);
        }

        [Fact]
        public void MergeWhereClause_AdditionalFragment_AppendedParenthesized()
        {
            // 追加片段（keyset OR 链等）参与同一括号规则并排在既有片段之后
            var merged = BuildTableRef(("\"Age\" > 18", Array.Empty<DbParameter>()))
                .MergeWhereClause("\"Id\" > @p0 OR \"Id\" < @p1");
            Assert.Equal("(\"Age\" > 18) AND (\"Id\" > @p0 OR \"Id\" < @p1)", merged);
        }

        [Fact]
        public void MergeWhereClause_AdditionalOnly_BareForm()
        {
            // 无既有片段时追加片段独占 WHERE（键集首页为空链常态不产生包裹括号）
            Assert.Equal("\"Id\" > @p0", BuildTableRef().MergeWhereClause("\"Id\" > @p0"));
        }

        [Fact]
        public void FlattenParameters_OrderFollowsFragmentOrder()
        {
            // 参数按片段顺序串联（与合并后 WHERE 的占位顺序一致）
            var p0 = DbAccess.ProviderFactory.ParameterBuilder.CreateParameter("p0", 1);
            var p1 = DbAccess.ProviderFactory.ParameterBuilder.CreateParameter("p1", 2);
            var flattened = BuildTableRef(("f0", new[] { p0 }), ("f1", new[] { p1 })).FlattenParameters();
            Assert.Equal(new[] { p0, p1 }, flattened);
        }

        [Fact]
        public void BuildBaseSelectSql_EntityForm_MatchesBuildSelectSqlProduct()
        {
            // 一致性基准（13 号 §2.4）：实体原样组装形态的直连产物与构建点 BuildSelectSql 产物完全一致，
            // 仅组合时机从构建点移到终结点
            var sqlBuilder = DbAccess.ProviderFactory.SqlBuilder;
            var dialect = DbAccess.ProviderFactory.SqlDialect;
            var metadata = EntityMetadataCache.GetMetadata(typeof(UserEntity));
            var tableRef = BuildTableRef(("\"Age\" > @p0", Array.Empty<DbParameter>()));

            var direct = tableRef.BuildBaseSelectSql(sqlBuilder);
            var expected = sqlBuilder.BuildSelectSql(
                dialect.QuoteTableName(metadata.Schema, metadata.TableName),
                metadata.GetQuotedColumnNames(dialect), "\"Age\" > @p0");

            Assert.Equal(expected, direct);
        }

        [Fact]
        public void BuildBaseSelectSql_Distinct_IsDirectPrefix_NoDerivedTable()
        {
            // 实体 DISTINCT 直连升级（12 号注 ① 随迁）：DISTINCT 为直连前缀，无全列 DISTINCT 派生表包裹
            var sql = BuildTableRef().BuildBaseSelectSql(DbAccess.ProviderFactory.SqlBuilder, distinct: true);
            Assert.StartsWith("SELECT DISTINCT", sql);
            Assert.DoesNotContain("SELECT DISTINCT * FROM (", sql);
        }

        [Fact]
        public void BuildBaseSelectSql_SelectExpression_ReplacesColumnList()
        {
            // 选择表达式替换映射列清单（直连聚合 COUNT / EXISTS 的 SELECT 1 形态），WHERE 片段照常并入
            var sql = BuildTableRef(("\"Age\" > @p0", Array.Empty<DbParameter>()))
                .BuildBaseSelectSql(DbAccess.ProviderFactory.SqlBuilder, selectExpression: "COUNT(*)");
            Assert.Contains("COUNT(*)", sql);
            Assert.DoesNotContain("\"Name\"", sql);
            Assert.Contains("\"Age\" > @p0", sql);
        }

        [Fact]
        public void BuildBaseSelectSql_OrderByAndAdditionalFragment_Composed()
        {
            // 排序子句与追加片段同语句组合（keyset 直连形态：OR 链并入 WHERE，窗口包裹前的基础查询无派生表）
            var sql = BuildTableRef(("\"Age\" > 18", Array.Empty<DbParameter>()))
                .BuildBaseSelectSql(DbAccess.ProviderFactory.SqlBuilder,
                    orderBy: "\"Id\" ASC", additionalWhereFragment: "\"Id\" > @p0 OR \"Id\" < @p1");
            Assert.Contains("ORDER BY", sql);
            Assert.Contains("(\"Age\" > 18) AND (\"Id\" > @p0 OR \"Id\" < @p1)", sql);
        }

        #endregion

        #region 分组层直连形态

        [Fact]
        public void GroupedLayer_TableRefOrigin_DirectFromNoDerivedTable()
        {
            // 分组直连（13 号 §3.1）：分组层 FROM 表 [WHERE 合并片段]，源查询派生表包裹消除
            var metadata = EntityMetadataCache.GetMetadata(typeof(UserEntity));
            var keyColumns = AggregateSqlTranslator.ParseKeySelector(
                (Expression<Func<UserEntity, string>>)(u => u.Name), metadata);
            var quotedTable = DbAccess.ProviderFactory.SqlDialect.QuoteTableName(metadata.Schema, metadata.TableName);

            var layer = GroupedLayerBuilder.Build(
                DbAccess, null, Array.Empty<DbParameter>(), metadata,
                keyColumns, new List<LambdaExpression>(), new List<GroupedOrderingTarget>(),
                projectionAggregates: null, exposeOrderingAggregates: false,
                tableRef: BuildTableRef(("\"Age\" > @p0", Array.Empty<DbParameter>())));

            Assert.Contains($"FROM {quotedTable}", layer.Sql);
            Assert.Contains("WHERE \"Age\" > @p0", layer.Sql);
            Assert.Contains("GROUP BY \"Name\"", layer.Sql);
            Assert.DoesNotContain(" FROM (", layer.Sql);
            Assert.Equal(Array.Empty<DbParameter>(), layer.Parameters);
        }

        [Fact]
        public async Task GroupedLayer_TableRefOrigin_ParametersFlowToCount()
        {
            // 分组直连的片段参数流入组数终结（COUNT 包裹保留，组数统计以分组层为行集）
            var count = await DbAccess.Set<UserEntity>()
                .Where(u => u.Age >= 30)
                .GroupBy(u => u.Age)
                .CountAsync();
            Assert.Equal(3, count);
        }

        #endregion

        #region 双起源结果集等价

        [Fact]
        public async Task DualOrigin_EntityAndWhere_SameRowsAndOrder()
        {
            var setRows = await DbAccess.Set<UserEntity>().Where(u => u.Age >= 30).OrderBy(u => u.Id).ToListAsync();
            var textRows = await DbAccess.FromSql<UserEntity>("SELECT Id, Name, Age FROM OriginUsers WHERE Age >= @Age", new { Age = 30 })
                .OrderBy(u => u.Id).ToListAsync();

            Assert.Equal(textRows.Select(r => (r.Id, r.Name, r.Age)), setRows.Select(r => (r.Id, r.Name, r.Age)));
        }

        [Fact]
        public async Task DualOrigin_Window_SamePage()
        {
            var setPage = await DbAccess.Set<UserEntity>().AsQuery().OrderBy(u => u.Age).ThenBy(u => u.Id).Skip(1).Take(2).ToListAsync();
            var textPage = await DbAccess.FromSql<UserEntity>("SELECT Id, Name, Age FROM OriginUsers")
                .OrderBy(u => u.Age).ThenBy(u => u.Id).Skip(1).Take(2).ToListAsync();

            Assert.Equal(textPage.Select(r => r.Id), setPage.Select(r => r.Id));
        }

        [Fact]
        public async Task DualOrigin_Aggregates_SameValues()
        {
            var setQuery = DbAccess.Set<UserEntity>().Where(u => u.Age >= 30);
            var textQuery = DbAccess.FromSql<UserEntity>("SELECT Id, Name, Age FROM OriginUsers WHERE Age >= @Age", new { Age = 30 });

            Assert.Equal(await textQuery.CountAsync(), await setQuery.CountAsync());
            Assert.Equal(await textQuery.SumAsync(u => u.Age), await setQuery.SumAsync(u => u.Age));
            Assert.Equal(await textQuery.AverageAsync(u => u.Age), await setQuery.AverageAsync(u => u.Age));
            Assert.Equal(await textQuery.MaxAsync(u => u.Age), await setQuery.MaxAsync(u => u.Age));
            Assert.Equal(await textQuery.MinAsync(u => u.Age), await setQuery.MinAsync(u => u.Age));
            Assert.Equal(await textQuery.AnyAsync(), await setQuery.AnyAsync());
            Assert.Equal(await textQuery.AllAsync(u => u.Age >= 30), await setQuery.AllAsync(u => u.Age >= 30));
        }

        [Fact]
        public async Task DualOrigin_Keyset_SamePages()
        {
            var setQuery = DbAccess.Set<UserEntity>().AsQuery().OrderBy(u => u.Id);
            var textQuery = DbAccess.FromSql<UserEntity>("SELECT Id, Name, Age FROM OriginUsers").OrderBy(u => u.Id);

            var setFirst = await setQuery.KeysetAfterAsync(null, 2);
            var textFirst = await textQuery.KeysetAfterAsync(null, 2);
            Assert.Equal(textFirst.Select(r => r.Id), setFirst.Select(r => r.Id));

            var setSecond = await setQuery.KeysetAfterAsync(setFirst[1], 2);
            var textSecond = await textQuery.KeysetAfterAsync(textFirst[1], 2);
            Assert.Equal(textSecond.Select(r => r.Id), setSecond.Select(r => r.Id));

            var setPrev = await setQuery.KeysetBeforeAsync(setSecond[1], 2);
            var textPrev = await textQuery.KeysetBeforeAsync(textSecond[1], 2);
            Assert.Equal(textPrev.Select(r => r.Id), setPrev.Select(r => r.Id));
        }

        [Fact]
        public async Task DualOrigin_Projection_SameRowsAndOrder()
        {
            var setProj = await DbAccess.Set<UserEntity>().Where(u => u.Age >= 30).OrderBy(u => u.Id)
                .Select(u => new { u.Name, u.Age }).ToListAsync();
            var textProj = await DbAccess.FromSql<UserEntity>("SELECT Id, Name, Age FROM OriginUsers WHERE Age >= @Age", new { Age = 30 })
                .OrderBy(u => u.Id).Select(u => new { u.Name, u.Age }).ToListAsync();

            Assert.Equal(textProj, setProj);
        }

        [Fact]
        public async Task DualOrigin_GroupedProjection_SameRows()
        {
            var setGroups = await DbAccess.Set<UserEntity>().AsQuery().GroupBy(u => u.Age)
                .Select(g => new { Age = g.Key, Cnt = g.Count() }).ToListAsync();
            var textGroups = await DbAccess.FromSql<UserEntity>("SELECT Id, Name, Age FROM OriginUsers")
                .GroupBy(u => u.Age).Select(g => new { Age = g.Key, Cnt = g.Count() }).ToListAsync();

            Assert.Equal(
                textGroups.OrderBy(g => g.Age).Select(g => (g.Age, g.Cnt)),
                setGroups.OrderBy(g => g.Age).Select(g => (g.Age, g.Cnt)));
        }

        [Fact]
        public async Task DualOrigin_Distinct_SameFoldedRowCount()
        {
            // TableRef 起源源行唯一（4 行）与 SqlText 起源源行翻倍（8 行）折叠后同数：去重锚定源行集，
            // 双起源语义一致
            Assert.Equal(4, await DbAccess.Set<UserEntity>().AsQuery().Distinct().CountAsync());
            Assert.Equal(4, await DbAccess.FromSql<UserEntity>(
                "SELECT Id, Name, Age FROM OriginUsers UNION ALL SELECT Id, Name, Age FROM OriginUsers")
                .Distinct().CountAsync());
        }

        [Fact]
        public async Task DualOrigin_DistinctThenWindow_SameDedupedPage()
        {
            var setQuery = DbAccess.Set<UserEntity>().AsQuery().Distinct().OrderBy(u => u.Name).Skip(1).Take(2);
            var textQuery = DbAccess.FromSql<UserEntity>(
                "SELECT Id, Name, Age FROM OriginUsers UNION ALL SELECT Id, Name, Age FROM OriginUsers")
                .Distinct().OrderBy(u => u.Name).Skip(1).Take(2);

            Assert.Equal((await textQuery.ToListAsync()).Select(r => r.Id), (await setQuery.ToListAsync()).Select(r => r.Id));
            Assert.Equal(2, (await textQuery.CountAsync()));
            Assert.Equal(2, (await setQuery.CountAsync()));
        }

        #endregion
    }
}
