using Moq;
using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using Xunit;

namespace Xbc.DbAccess.UnitTests.Extensions
{
    /// <summary>
    /// FormattableString 插值参数化扩展测试：骨架解析（占位符替换/花括号反转义/对齐格式说明符）、
    /// 字面量内占位符拒绝、无占位符退化、占位符编号校验、经真实参数转换管道的包装委托与集合展开。
    /// </summary>
    public class DbAccessInterpolatedExtensionsTests
    {
        #region 测试桩

        private sealed class StubParameter : DbParameter
        {
            public override DbType DbType { get; set; }
            public override ParameterDirection Direction { get; set; }
            public override bool IsNullable { get; set; }
            public override string ParameterName { get; set; }
            public override int Size { get; set; }
            public override string SourceColumn { get; set; }
            public override bool SourceColumnNullMapping { get; set; }
            public override object Value { get; set; }

            public override void ResetDbType()
            {
            }
        }

        /// <summary>带 @ 前缀的参数构建器桩（方言前缀约定与 SQL Server 一致）。</summary>
        private sealed class StubParameterBuilder : IDbParameterBuilder
        {
            public string ParameterPrefix => "@";

            public string GetParameterName(string name) => ParameterPrefix + name;

            public object NormalizeDbValue(object value) => value;

            public DbParameter CreateParameter(string name, object value, DbType? dbType = null)
            {
                return new StubParameter { ParameterName = GetParameterName(name), Value = value, DbType = dbType ?? 0 };
            }

            public DbParameter CreateParameter(string name, object value, DbType? dbType, ParameterDirection direction, int? size = null)
            {
                return new StubParameter { ParameterName = GetParameterName(name), Value = value, DbType = dbType ?? 0, Direction = direction, Size = size ?? 0 };
            }
        }

        /// <summary>构建仅注入参数构建器的 IDbAccess 桩（扩展方法内的真实转换管道全部可运行）。</summary>
        private static Mock<IDbAccess> CreateDbAccessStub()
        {
            var factory = new Mock<DbAccessProviderFactory>();
            factory.Setup(f => f.ParameterBuilder).Returns(new StubParameterBuilder());

            var dbAccess = new Mock<IDbAccess>();
            dbAccess.Setup(x => x.ProviderFactory).Returns(factory.Object);
            return dbAccess;
        }

        #endregion

        #region 骨架解析核心

        [Fact]
        public void ResolveInterpolatedSql_ReplacesHolesWithDialectPrefixedParameters()
        {
            var name = "张三";
            var (sql, parameters) = DbAccessInterpolatedExtensions.ResolveInterpolatedSql(
                CreateDbAccessStub().Object, $"SELECT * FROM T WHERE Age = {18} AND Name = {name}");

            Assert.Equal("SELECT * FROM T WHERE Age = @fs_0 AND Name = @fs_1", sql);
            Assert.Equal(2, parameters.Count);
            Assert.Equal(18, parameters["fs_0"]);
            Assert.Equal("张三", parameters["fs_1"]);
        }

        [Fact]
        public void ResolveInterpolatedSql_UnescapesLiteralBraces_JsonLiteralNotMisjudged()
        {
            // 骨架级 {{ }} 转义与 SQL 引用无关：单引号字面量内的 JSON 花括号同样反转义（{{"a":1}} → {"a":1}），
            // 且引用内的 " 不切换引用态（同引号才闭合），后续占位符正常替换
            var (sql, parameters) = DbAccessInterpolatedExtensions.ResolveInterpolatedSql(
                CreateDbAccessStub().Object, FormattableStringFactory.Create("SELECT '{{\"a\":1}}' AS J FROM T WHERE A = {0}", new object[] { 5 }));

            Assert.Equal("SELECT '{\"a\":1}' AS J FROM T WHERE A = @fs_0", sql);
            Assert.Equal(5, parameters["fs_0"]);
        }

        [Fact]
        public void ResolveInterpolatedSql_HoleInsideLiteral_Throws()
        {
            // 占位符位于字面量内（'%{0}%'）不会绑定值，静默错数据不可接受，显式拒绝
            var ex = Assert.Throws<NotSupportedException>(
                () => DbAccessInterpolatedExtensions.ResolveInterpolatedSql(
                    CreateDbAccessStub().Object, $"SELECT * FROM T WHERE Name LIKE '%{"%张%"}'"));

            Assert.Contains("字符串字面量", ex.Message);
        }

        [Fact]
        public void ResolveInterpolatedSql_DuplicateHoleNumber_SharesSingleParameter()
        {
            // 手工构建骨架重复引用同一占位符编号：共享同一参数（编译器对源码重复表达式各发独立占位符，重复编号仅手工构建可达）
            var (sql, parameters) = DbAccessInterpolatedExtensions.ResolveInterpolatedSql(
                CreateDbAccessStub().Object, FormattableStringFactory.Create("{0} | {0}", new object[] { 1.5m }));

            Assert.Equal("@fs_0 | @fs_0", sql);
            Assert.Single(parameters);
            Assert.Equal(1.5m, parameters["fs_0"]);
        }

        [Fact]
        public void ResolveInterpolatedSql_AlignmentFormatSpecifiers_SkippedInText()
        {
            // 对齐与格式说明符（{0,5:N2}）无参数化语义：占位符仅替换 {N} 本身，说明符不参与文本
            var (sql, parameters) = DbAccessInterpolatedExtensions.ResolveInterpolatedSql(
                CreateDbAccessStub().Object, FormattableStringFactory.Create("{0,5:N2}", new object[] { 1.5m }));

            Assert.Equal("@fs_0", sql);
            Assert.Equal(1.5m, parameters["fs_0"]);
        }

        [Fact]
        public void ResolveInterpolatedSql_NoHoles_ReturnsUnescapedTextWithNullParameters()
        {
            var (sql, parameters) = DbAccessInterpolatedExtensions.ResolveInterpolatedSql(
                CreateDbAccessStub().Object, $"SELECT '{{x}}' FROM T");

            Assert.Equal("SELECT '{x}' FROM T", sql);
            Assert.Null(parameters);
        }

        [Fact]
        public void ResolveInterpolatedSql_NoHolesPlain_TextUnescapedViaBclFormatSemantics()
        {
            // 无占位符形态委托 BCL：ToString = string.Format(Format)，{{ 与 }} 转义仍还原，0 参时文化无关
            FormattableString fs = $"SELECT 1 -- 123456";
            var (sql, parameters) = DbAccessInterpolatedExtensions.ResolveInterpolatedSql(
                CreateDbAccessStub().Object, fs);

            Assert.Equal(fs.ToString(), sql);
            Assert.Null(parameters);
        }

        [Fact]
        public void ResolveInterpolatedSql_NoHoles_ClosingBraceOnlyEscapes_Unescaped()
        {
            // 仅有闭花括号转义的骨架（快路径标记须含 }}）；连续转义单遍折叠（}}}} → }}，
            // 两趟顺序 Replace 会把上一趟输出再折叠一次，此处锁定单遍语义）
            var (closingOnly, _) = DbAccessInterpolatedExtensions.ResolveInterpolatedSql(
                CreateDbAccessStub().Object, $"}}");
            var (sequential, _) = DbAccessInterpolatedExtensions.ResolveInterpolatedSql(
                CreateDbAccessStub().Object, $"}}}}");

            Assert.Equal("}", closingOnly);
            Assert.Equal("}}", sequential);
        }

        [Fact]
        public void ResolveInterpolatedSql_HoleNumberOutOfRange_Throws()
        {
            // 手工构建骨架（占位符编号 3 但仅 1 个值）：骨架与值数组不一致显式失败
            var ex = Assert.Throws<ArgumentException>(
                () => DbAccessInterpolatedExtensions.ResolveInterpolatedSql(
                    CreateDbAccessStub().Object, FormattableStringFactory.Create("{3}", new object[] { 1 })));

            Assert.Contains("超出提供的值个数", ex.Message);
        }

        [Fact]
        public void ResolveInterpolatedSql_NonSequentialHoleNumbers_MapByNumber()
        {
            // 手工构建骨架允许占位符编号乱序：按编号映射值（编译器产出的骨架恒为顺序编号，此处锁定解析语义）
            var (sql, parameters) = DbAccessInterpolatedExtensions.ResolveInterpolatedSql(
                CreateDbAccessStub().Object, FormattableStringFactory.Create("{1} = {0}", new object[] { "A", "B" }));

            Assert.Equal("@fs_1 = @fs_0", sql);
            Assert.Equal("A", parameters["fs_0"]);
            Assert.Equal("B", parameters["fs_1"]);
        }

        #endregion

        #region 包装委托与参数转换管道集成

        [Fact]
        public async Task ExecuteNonQueryInterpolatedAsync_DelegatesWithRewrittenTextAndConvertedParameters()
        {
            var dbAccess = CreateDbAccessStub();
            string capturedSql = null;
            DbParameter[] capturedParameters = null;
            dbAccess.Setup(x => x.ExecuteNonQueryAsync(It.IsAny<string>(), It.IsAny<DbParameter[]>(), It.IsAny<CancellationToken>()))
                .Returns<string, DbParameter[], CancellationToken>((sql, parameters, _) =>
                {
                    capturedSql = sql;
                    capturedParameters = parameters;
                    return Task.FromResult(7);
                });

            var affected = await DbAccessInterpolatedExtensions.ExecuteNonQueryInterpolatedAsync(
                dbAccess.Object, $"UPDATE T SET Name = {"李四"} WHERE Id = {9}");

            Assert.Equal(7, affected);
            // 经真实 ConvertToDbParameters 管道：字典已转为方言前缀参数
            Assert.Equal("UPDATE T SET Name = @fs_0 WHERE Id = @fs_1", capturedSql);
            Assert.Equal(2, capturedParameters.Length);
            Assert.Equal("@fs_0", capturedParameters[0].ParameterName);
            Assert.Equal("李四", capturedParameters[0].Value);
            Assert.Equal("@fs_1", capturedParameters[1].ParameterName);
            Assert.Equal(9, capturedParameters[1].Value);
        }

        [Fact]
        public async Task ExecuteNonQueryInterpolatedAsync_NullHole_BecomesDbNull()
        {
            var dbAccess = CreateDbAccessStub();
            DbParameter[] capturedParameters = null;
            dbAccess.Setup(x => x.ExecuteNonQueryAsync(It.IsAny<string>(), It.IsAny<DbParameter[]>(), It.IsAny<CancellationToken>()))
                .Returns<string, DbParameter[], CancellationToken>((_, parameters, _) =>
                {
                    capturedParameters = parameters;
                    return Task.FromResult(1);
                });

            await DbAccessInterpolatedExtensions.ExecuteNonQueryInterpolatedAsync(
                dbAccess.Object, $"UPDATE T SET Remark = {(string)null} WHERE Id = {1}");

            Assert.Null(capturedParameters[0].Value);
        }

        [Fact]
        public async Task ExecuteNonQueryInterpolatedAsync_CollectionHole_ExpandsToInParameterList()
        {
            // 集合占位符复用字典参数形态的 IN 展开机制：占位符 @fs_0 原地展开为 (@fs_0_0, @fs_0_1)
            var ids = new List<int> { 3, 8 };
            var dbAccess = CreateDbAccessStub();
            string capturedSql = null;
            DbParameter[] capturedParameters = null;
            dbAccess.Setup(x => x.ExecuteNonQueryAsync(It.IsAny<string>(), It.IsAny<DbParameter[]>(), It.IsAny<CancellationToken>()))
                .Returns<string, DbParameter[], CancellationToken>((sql, parameters, _) =>
                {
                    capturedSql = sql;
                    capturedParameters = parameters;
                    return Task.FromResult(2);
                });

            await DbAccessInterpolatedExtensions.ExecuteNonQueryInterpolatedAsync(
                dbAccess.Object, $"DELETE FROM T WHERE Id IN ({ids})");

            Assert.Equal("DELETE FROM T WHERE Id IN (@fs_0_0, @fs_0_1)", capturedSql);
            Assert.Equal(2, capturedParameters.Length);
            Assert.Equal("@fs_0_0", capturedParameters[0].ParameterName);
            Assert.Equal(3, capturedParameters[0].Value);
            Assert.Equal("@fs_0_1", capturedParameters[1].ParameterName);
            Assert.Equal(8, capturedParameters[1].Value);
        }

        [Fact]
        public async Task ExecuteScalarInterpolatedAsync_Generic_ConvertsResultType()
        {
            var dbAccess = CreateDbAccessStub();
            dbAccess.Setup(x => x.ExecuteScalarAsync(It.IsAny<string>(), It.IsAny<DbParameter[]>(), It.IsAny<CancellationToken>()))
                .Returns(Task.FromResult<object>(42L));

            var result = await DbAccessInterpolatedExtensions.ExecuteScalarInterpolatedAsync<int>(
                dbAccess.Object, $"SELECT COUNT(*) FROM T WHERE A = {1}");

            Assert.Equal(42, result);
        }

        [Fact]
        public void ResolveInterpolatedSql_OversizedHoleNumber_ThrowsFriendlyError()
        {
            // 手工构建骨架的超长数字串：TryParse 拦截而非原始 OverflowException（先于范围检查执行）
            var dbAccess = CreateDbAccessStub();
            var skeleton = FormattableStringFactory.Create("{99999999999999}", new object[] { 1 });

            var exception = Assert.Throws<ArgumentException>(() =>
                DbAccessInterpolatedExtensions.ResolveInterpolatedSql(dbAccess.Object, skeleton));

            Assert.Contains("插值占位符编号", exception.Message);
        }

        #endregion
    }
}
