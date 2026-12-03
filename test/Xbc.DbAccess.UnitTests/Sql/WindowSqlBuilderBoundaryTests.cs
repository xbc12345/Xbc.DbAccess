using System.Text.RegularExpressions;
using Xbc.DbAccess.Oracle;
using Xbc.DbAccess.SqlServer;
using Xunit;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// 窗口构建器行号边界测试（ROW_NUMBER/ROWNUM 兼容形态的 offset+fetch 计算不得在 int 域回绕）。
    /// </summary>
    public class WindowSqlBuilderBoundaryTests
    {
        /// <summary>
        /// 未重写 Core 的窗口构建器，走基类默认回退路径（BuildRowNumberWindowSql）。
        /// </summary>
        private sealed class BaseFallbackWindowBuilder : WindowSqlBuilderBase
        {
            public BaseFallbackWindowBuilder() : base(SqlServerDialect.Instance)
            {
            }
        }

        /// <summary>
        /// 从窗口 WHERE 条件提取行号上界（<= 之后的整数）。
        /// </summary>
        private static string ExtractUpperBound(string sql)
        {
            var match = Regex.Match(sql, @"<=\s*(\d+)");
            Assert.True(match.Success, $"窗口 SQL 缺少行号上界：{sql}");
            return match.Groups[1].Value;
        }

        [Fact]
        public void SqlServer_RowNumber路径_offset接近上限_上界不回绕()
        {
            var sql = SqlServerWindowSqlBuilder.Instance.BuildWindowSql("SELECT * FROM Users", int.MaxValue, 1, "[Id] ASC");

            Assert.Equal("2147483648", ExtractUpperBound(sql));
        }

        [Fact]
        public void Oracle_RowNum路径_offset接近上限_上界不回绕()
        {
            var sql = OracleWindowSqlBuilder.Instance.BuildWindowSql("SELECT 1 FROM DUAL", int.MaxValue, 1, "\"X\" ASC");

            Assert.Equal("2147483648", ExtractUpperBound(sql));
        }

        [Fact]
        public void 基类回退路径_offset接近上限_上界不回绕()
        {
            var sql = new BaseFallbackWindowBuilder().BuildWindowSql("SELECT * FROM Users", int.MaxValue, 1, "[Id] ASC");

            Assert.Equal("2147483648", ExtractUpperBound(sql));
        }

        [Fact]
        public void SqlServer_RowNumber路径_常规范围_上界保持原语义()
        {
            var sql = SqlServerWindowSqlBuilder.Instance.BuildWindowSql("SELECT * FROM Users", 5, 10, "[Id] ASC");

            Assert.Equal("15", ExtractUpperBound(sql));
        }
    }
}
