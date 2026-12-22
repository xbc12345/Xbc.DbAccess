using System.Text.RegularExpressions;
using Xbc.DbAccess.SqlServer;
using Xunit;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// 窗口构建器行号上界计算测试。
    /// </summary>
    public class WindowSqlBuilderBoundaryTests
    {
        /// <summary>
        /// 从窗口 WHERE 条件提取行号上界（&lt;= 之后的整数）。
        /// </summary>
        private static string ExtractUpperBound(string sql)
        {
            var match = Regex.Match(sql, @"<=\s*(\d+)");
            Assert.True(match.Success, $"窗口 SQL 缺少行号上界：{sql}");
            return match.Groups[1].Value;
        }

        [Fact]
        public void SqlServer_RowNumber路径_常规范围_上界保持原语义()
        {
            var sql = SqlServerWindowSqlBuilder.Instance.BuildWindowSql("SELECT * FROM Users", 5, 10, "[Id] ASC");

            Assert.Equal("15", ExtractUpperBound(sql));
        }
    }
}
