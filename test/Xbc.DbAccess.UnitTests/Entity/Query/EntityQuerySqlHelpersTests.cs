using Xbc.DbAccess.Entity;
using Xunit;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// EntityQuerySqlHelpers 基础 SQL 清理的单元测试：EnsureBaseSqlNoOrderBy 的去尾分号/空白清理。
    /// <para>ORDER BY 为调用者契约（框架不做词法检测），无对应异常用例。</para>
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
    }
}
