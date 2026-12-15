using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using Xbc.DbAccess.Entity;
using Xbc.DbAccess.Oracle;
using Xbc.DbAccess.Sqlite;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// Oracle（TreatsEmptyStringAsNull=true，空串即 NULL）下空串不等谓词的 SQL 形态回归测试。
    /// <para>Oracle 中 '' 即 NULL：<c>col &lt;&gt; ''</c> 等价 <c>col &lt;&gt; NULL</c>，对任何行（含 NULL 行）结果恒为 UNKNOWN，
    /// 因此含 <c>&lt;&gt; ''</c> 的谓词永不命中。SqlPredicateTranslatorBase 的两处不等形态按方言退化为
    /// IS NOT NULL：比较流程的空串内联（<c>x.Name != ""</c>）与 BuildEmptinessComparisons 的取反 IsNullOrEmpty
    /// 合取（第二子句恒 UNKNOWN，裁剪后整个组合退化为仅 null 比较）。</para>
    /// <para>无 Oracle 环境，本组测试以生成 SQL 形态文本锁定行为：回归项断言两种形态的退化产物均为 IS NOT NULL；
    /// 对照项断言 SQLite 方言（TreatsEmptyStringAsNull=false）同形态保持原样且语义正确（空串是正常值），
    /// 说明退化仅在空串即 NULL 方言生效。</para>
    /// </summary>
    public class OracleEmptyStringPredicateTranslationTests
    {
        #region 测试实体

        [XbcDbEntity.Table("EmptyStringRows")]
        public class EmptyStringRow
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; }
        }

        #endregion

        /// <summary>
        /// 以指定方言翻译谓词，返回 WHERE 片段与参数（本组谓词均为空串内联/NULL 比较，不产生参数）。
        /// </summary>
        private static WhereClauseTranslation Translate(Expression<Func<EmptyStringRow, bool>> predicate, ISqlDialect dialect)
        {
            return new WhereClauseTranslator(
                EntityMetadataCache.GetMetadata(typeof(EmptyStringRow)),
                dialect,
                new PrefixOnlyParameterBuilder(),
                new ParameterNameAllocator())
                .Translate(predicate);
        }

        /// <summary>
        /// 纯翻译测试用参数构建器：@ 前缀 + 最小 DbParameter 桩（仅承载 ParameterName/Value/DbType）。
        /// </summary>
        private sealed class PrefixOnlyParameterBuilder : IDbParameterBuilder
        {
            public string ParameterPrefix => "@";

            public string GetParameterName(string name) => "@" + name;

            public object NormalizeDbValue(object value) => value;

            public DbParameter CreateParameter(string name, object value, DbType? dbType = null)
                => CreateParameter(name, value, dbType, ParameterDirection.Input);

            public DbParameter CreateParameter(string name, object value, DbType? dbType, ParameterDirection direction, int? size = null)
            {
                var parameter = new StubDbParameter
                {
                    ParameterName = GetParameterName(name),
                    Value = value ?? DBNull.Value
                };

                if (dbType.HasValue)
                    parameter.DbType = dbType.Value;

                return parameter;
            }
        }

        /// <summary>
        /// 断言用途的最小 DbParameter 桩：仅承载 ParameterName/Value/DbType，其余成员为空实现。
        /// </summary>
        private sealed class StubDbParameter : DbParameter
        {
            public override DbType DbType { get; set; } = DbType.Object;
            public override ParameterDirection Direction { get; set; }
            public override bool IsNullable { get; set; }
            public override string ParameterName { get; set; }
            public override int Size { get; set; }
            public override string SourceColumn { get; set; }
            public override bool SourceColumnNullMapping { get; set; }
            public override DataRowVersion SourceVersion { get; set; }
            public override object Value { get; set; }

            public override void ResetDbType()
            {
                DbType = DbType.Object;
            }
        }

        #region Oracle 方言改写验证

        [Fact]
        public void Translate_NotEqualEmptyString_OnOracle_退化为ISNOTNULL()
        {
            // x.Name != "" 在空串即 NULL 方言下改写为 "Name" IS NOT NULL
            //（Oracle 中 '' 即 NULL，<> '' 恒 UNKNOWN 永不命中，「不等于空串」等价于「非 NULL」），
            // 非空字符串行全部命中，不再恒 UNKNOWN 漏查
            var result = Translate(r => r.Name != "", OracleDialect.Instance);

            Assert.Equal("\"Name\" IS NOT NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_NegatedIsNullOrEmpty_OnOracle_整体退化为ISNOTNULL()
        {
            // !IsNullOrEmpty 在空串即 NULL 方言下整个组合退化为 "Name" IS NOT NULL
            //（「非 NULL 且非空串」在该方言等价于「非 NULL」，改写组合的第二合取 <> '' 经比较流程
            // 同样退化为 IS NOT NULL，改写入口先行裁剪，避免产出加倍谓词）
            var result = Translate(r => !string.IsNullOrEmpty(r.Name), OracleDialect.Instance);

            Assert.Equal("\"Name\" IS NOT NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_NegatedIsNullOrWhiteSpace_OnOracle_按NULL比较退化_无恒UNKNOWN形态()
        {
            // 取反 IsNullOrWhiteSpace 在空串即 NULL 方言下判定基准退化为 null 常量
            //（BuildEmptinessComparisons 的基准退化条件 isWhiteSpace && TreatsEmptyStringAsNull 命中），
            // 生成 TRIM 产物 IS NOT NULL——该形态在方言退化条件下语义正确：空白行由 TRIM(' ') 归 NULL 排除，
            // 空串行本就以 NULL 存储，不含 <> '' 恒 UNKNOWN 子句
            var result = Translate(r => !string.IsNullOrWhiteSpace(r.Name), OracleDialect.Instance);

            Assert.Equal("(\"Name\" IS NOT NULL AND LTRIM(RTRIM(\"Name\")) IS NOT NULL)", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_IsNullOrEmpty_OnOracle_空串分支冗余但无害()
        {
            // 对照：正向 IsNullOrEmpty 的 "= ''" 分支在 Oracle 恒 UNKNOWN，属冗余而非缺陷——
            // 空串行在 Oracle 中本就以 NULL 存储，由 IS NULL 分支命中，整体语义正确
            var result = Translate(r => string.IsNullOrEmpty(r.Name), OracleDialect.Instance);

            Assert.Equal("(\"Name\" IS NULL OR \"Name\" = '')", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        #endregion

        #region 非 Oracle 方言对照

        [Fact]
        public void Translate_同形态谓词_OnSqlite_空串为正常值_语义正确()
        {
            // 对照：同一 SQL 形态在 SQLite（TreatsEmptyStringAsNull=false）下语义正确——
            // '' 是正常存储值，<> '' 恰当排除空串行，IS NOT NULL AND <> '' 恰当命中非空行；
            // 证明该退化形态为 Oracle 特有（同形态 SQL 语义随方言分裂）
            var notEqual = Translate(r => r.Name != "", SqliteDialect.Instance);
            Assert.Equal("\"Name\" <> ''", notEqual.WhereClause);
            Assert.Empty(notEqual.Parameters);

            var negatedIsNullOrEmpty = Translate(r => !string.IsNullOrEmpty(r.Name), SqliteDialect.Instance);
            Assert.Equal("(\"Name\" IS NOT NULL AND \"Name\" <> '')", negatedIsNullOrEmpty.WhereClause);
            Assert.Empty(negatedIsNullOrEmpty.Parameters);
        }

        #endregion
    }
}
