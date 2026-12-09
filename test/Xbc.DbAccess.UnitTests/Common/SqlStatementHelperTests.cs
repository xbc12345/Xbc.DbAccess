using Xunit;

namespace Xbc.DbAccess.UnitTests.Common
{
    /// <summary>
    /// SqlStatementHelper 的单元测试：ContainsOrderByClause 的引用感知检测（字符串字面量内的「ORDER BY」文本不计入，
    /// 词边界与跨行空白规则）。
    /// </summary>
    public class SqlStatementHelperTests
    {
        #region ContainsOrderByClause（ORDER BY 子句检测）

        [Theory]
        [InlineData("SELECT * FROM T ORDER BY Id")]
        [InlineData("select * from t order by id")]// 大小写不敏感
        [InlineData("SELECT * FROM T\r\nORDER\r\nBY Id")]// ORDER 与 BY 之间跨行空白
        [InlineData("SELECT * FROM T WHERE Memo = 'x' ORDER BY Id")]// 字面量之后
        [InlineData("SELECT * FROM T WHERE Memo = 'it''s' ORDER BY Id")]// '' 转义闭合后
        public void ContainsOrderByClause_StructureOrderBy_Detected(string sql)
        {
            Assert.True(SqlStatementHelper.ContainsOrderByClause(sql));
        }

        [Theory]
        [InlineData("SELECT * FROM T")]// 无 ORDER BY
        [InlineData("SELECT * FROM T WHERE Memo = '请 ORDER BY 我'")]// 字面量内的 ORDER BY 不计入
        [InlineData("SELECT * FROM T WHERE Memo = \"排序 ORDER BY 规则\"")]// 双引号内（MySQL 字符串）
        [InlineData("SELECT * FROM T WHERE Memo = `排序 ORDER BY 规则`")]// 反引号内（MySQL 标识符）
        [InlineData("SELECT * FROM T WHERE Memo = 'ORDERED'")]// 词尾紧贴标识符（ORDERED）
        [InlineData("SELECT * FROM T WHERE Memo = 'REORDER BY'")]// 词首紧贴标识符（REORDER）
        [InlineData("SELECT * FROM T WHERE Memo = 'ORDER BYE'")]// BY 词尾紧贴标识符
        [InlineData("SELECT * FROM T WHERE Memo = '排序' ORDER")]// 末尾孤立 ORDER（无后续 BY）
        public void ContainsOrderByClause_NoStructureOrderBy_NotDetected(string sql)
        {
            Assert.False(SqlStatementHelper.ContainsOrderByClause(sql));
        }

        [Fact]
        public void ContainsOrderByClause_LiteralAndStructureMixed_Detected()
        {
            // 字面量内的 ORDER BY 不计入，字面量外的结构 ORDER BY 正常命中
            var sql = "SELECT * FROM T WHERE Memo = 'ORDER BY 说明' ORDER BY Id";

            Assert.True(SqlStatementHelper.ContainsOrderByClause(sql));
        }

        [Theory]
        [InlineData("SELECT ROW_NUMBER() OVER (ORDER BY Id) AS rn FROM T")]// OVER 括号规格（窗口函数成分，派生表包裹后仍合法）
        [InlineData("SELECT ROW_NUMBER() OVER(ORDER BY Id) AS rn FROM T")]// OVER 与括号间无空白
        [InlineData("SELECT ROW_NUMBER() over (order by id) AS rn FROM T")]// 大小写不敏感
        [InlineData("SELECT SUM(Amount) OVER (PARTITION BY Dept ORDER BY Id, Name) FROM T")]// PARTITION + 多键规格
        [InlineData("SELECT * FROM T -- 排序说明：ORDER BY Id\nWHERE Age > 18")]// 行注释内的 ORDER BY 不计入
        [InlineData("/* 排序规则 ORDER BY Id */ SELECT * FROM T")]// 块注释前置
        [InlineData("SELECT [Order By] FROM T")]// 方括号标识符引用（SQL Server）
        [InlineData("SELECT [Order By], [Name]]]x] FROM T")]// 方括号 ] ] 双写转义后闭合
        public void ContainsOrderByClause_NonStatementContexts_NotDetected(string sql)
        {
            // 非语句语境（OVER 规格/注释/方括号标识符）内的 ORDER BY 不计入，避免误拒合法 SQL
            Assert.False(SqlStatementHelper.ContainsOrderByClause(sql));
        }

        [Fact]
        public void ContainsOrderByClause_OverSpanAndRealOrderByMixed_Detected()
        {
            // OVER 括号规格整段跳过后，其后的语句级 ORDER BY 正常命中
            var sql = "SELECT ROW_NUMBER() OVER (ORDER BY Id) AS rn FROM T ORDER BY rn";

            Assert.True(SqlStatementHelper.ContainsOrderByClause(sql));
        }

        [Fact]
        public void ContainsOrderByClause_IdentifierOverWithoutParens_StillDetected()
        {
            // 独立成词的 Over 标识符（无括号跟随）不触发窗口规格跳过，其后的 ORDER BY 正常命中
            var sql = "SELECT Over FROM T ORDER BY Id";

            Assert.True(SqlStatementHelper.ContainsOrderByClause(sql));
        }

        #endregion
    }
}
