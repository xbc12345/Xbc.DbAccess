using System.Data;
using System.Linq.Expressions;
using Xbc.DbAccess.Common;
using Xbc.DbAccess.Entity;
using Xbc.DbAccess.Sqlite;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Extensions
{
    /// <summary>
    /// 动态参数管道（DbParameterConversionExtensions.TryExpandCollection）若对集合中的 null 元素照常
    /// 绑定 DBNull 参数，会展开为 IN (@p0, NULL)。SQL 中 IN 与 NULL 比较恒为 UNKNOWN，列值为 NULL 的行永不命中，
    /// 与实体层 TranslateIn 的 null 语义（null 元素剔除 IN、单独翻译为 OR col IS NULL，与 C# Contains 对 null 列
    /// 返回 true 一致）相反。
    /// <para>null 元素跳过，不参与 IN 匹配（参数只含非 null 值），与 SQL IN 的 NULL 永不命中语义一致；
    /// 全 null 集合与空集合同路径显式失败。</para>
    /// </summary>
    public class DbParameterConversionNullElementTests : Infrastructure.SqliteTestBase
    {
        [Fact]
        public void Convert_匿名对象集合含null元素_null元素被过滤()
        {
            string sql = "SELECT * FROM T WHERE Id IN (@Ids)";

            var parameters = DbAccess.ConvertToDbParameters(new { Ids = new object[] { 1, null } }, ref sql);

            // null 元素被过滤，参数只含非 null 值（SQL 只展开非 null 元素的参数占位符）
            Assert.Equal("SELECT * FROM T WHERE Id IN (@Ids_0)", sql);
            var parameter = Assert.Single(parameters);
            Assert.Equal("@Ids_0", parameter.ParameterName);
            Assert.Equal(1, parameter.Value);
        }

        [Fact]
        public void Convert_可空集合含null元素_null元素被过滤()
        {
            string sql = "SELECT * FROM T WHERE Score IN (@Scores)";

            var parameters = DbAccess.ConvertToDbParameters(new { Scores = new List<int?> { 1, null } }, ref sql);

            // null 元素同样被过滤（与实体层 TranslateIn 的剔除语义对齐）
            Assert.Equal("SELECT * FROM T WHERE Score IN (@Scores_0)", sql);
            var parameter = Assert.Single(parameters);
            Assert.Equal("@Scores_0", parameter.ParameterName);
            Assert.Equal(1, parameter.Value);
        }

        [Fact]
        public void TranslateIn_实体层集合含null元素_剔除并生成OR_IS_NULL析取()
        {
            // 对照：实体层 TranslateIn（SqlPredicateTranslatorBase:579-612）对 null 元素剔除 IN 展开、
            // 单独翻译为 OR col IS NULL——证明动态参数管道与实体层对 null 集合元素的语义相反
            var scores = new List<int?> { 1, null };
            Expression<Func<NullElementRow, bool>> predicate = r => scores.Contains(r.Score);

            var result = new WhereClauseTranslator(
                EntityMetadataCache<NullElementRow>.Metadata,
                SqliteDialect.Instance,
                SqliteParameterBuilder.Instance,
                new ParameterNameAllocator())
                .Translate(predicate);

            Assert.Equal("(\"Score\" IN (@Score_0) OR \"Score\" IS NULL)", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("@Score_0", parameter.ParameterName);
            Assert.Equal(1, parameter.Value);
        }

        #region 测试实体

        [XbcDbEntity.Table("NullElementRows")]
        public class NullElementRow
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public int? Score { get; set; }
        }

        #endregion
    }
}
