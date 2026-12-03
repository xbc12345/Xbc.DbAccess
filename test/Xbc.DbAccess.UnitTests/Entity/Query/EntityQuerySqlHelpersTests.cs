using Xbc.DbAccess.Entity;
using Xunit;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// EntityQuerySqlHelpers 基础 SQL 校验的单元测试：EnsureBaseSqlNoOrderBy 的去尾分号/空白清理与 ORDER BY 拒绝
    /// （实体侧异常描述；检测原语用例见 Sql\SqlStatementHelperTests）。
    /// </summary>
    public class EntityQuerySqlHelpersTests
    {
        [Fact]
        public void EnsureBaseSqlNoOrderBy_TrimsSemicolonAndWhitespace()
        {
            Assert.Equal("SELECT * FROM T", EntityQuerySqlHelpers.EnsureBaseSqlNoOrderBy("  SELECT * FROM T;  \n"));
        }

        [Fact]
        public void EnsureBaseSqlNoOrderBy_TrimsInterleavedSemicolonsAndWhitespace()
        {
            // 尾部分号与空白交错（TrimSql 回扫一次移除任意交错组合）
            Assert.Equal("SELECT * FROM T", EntityQuerySqlHelpers.EnsureBaseSqlNoOrderBy("  SELECT * FROM T;\r;\t"));
        }

        [Fact]
        public void EnsureBaseSqlNoOrderBy_WithOrderBy_ThrowsInvalidOperationException()
        {
            Assert.Throws<InvalidOperationException>(() => EntityQuerySqlHelpers.EnsureBaseSqlNoOrderBy("SELECT * FROM T ORDER BY Id"));
        }
    }
}
