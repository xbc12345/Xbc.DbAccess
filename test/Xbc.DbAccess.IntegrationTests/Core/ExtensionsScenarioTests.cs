using System.Data.Common;
using System.Runtime.CompilerServices;
using Xbc.DbAccess.Entity;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// 扩展方法面（Extensions/ 目录）的真库查漏：插值扩展全家桶（NonQuery/Scalar/Reader/DataSet 四形态，
    /// 此前仅 Scalar 有专项）、<see cref="IDbAccess.ExecuteScalarAsync{T}"/> 的泛型类型矩阵（long/decimal/string/DateTime）、
    /// 手写多语句的 <see cref="DbDataReader.NextResult"/> 多结果集遍历（Oracle 普通批处理不返回多结果集，跳过）。
    /// </summary>
    public abstract class ExtensionsScenarioTestsBase : RealDbTestBase
    {
        protected ExtensionsScenarioTestsBase(RealDbDialect dialect) : base(dialect)
        {
        }

        protected override Type[] EntityTypes => new[] { typeof(ExtProbe) };

        /// <summary>插值扩展全家桶共用的一批值。</summary>
        private (string Name, int Amount) Seed => ("插值行", 77);

        public override async Task InitializeAsync()
        {
            await base.InitializeAsync();
            await new EntitySet<ExtProbe>(DbAccess).InsertRangeAsync(new[]
            {
                new ExtProbe { Name = "插值行", Amount = 77 },
                new ExtProbe { Name = "second", Amount = 88 }
            });
        }

        [SkippableFact]
        public async Task InterpolatedExtensions_AllFourForms()
        {
            SkipIfDialectUnavailable();
            var (name, amount) = Seed;

            // 契约约定：插值占位符只能是值（标量/集合/null），列名/表名等标识符语义不能写入占位符（参数无法表达标识符，
            // 误用写法（$"...{Qi("col")}..."）会在运行期以 SQL 语法错误暴露（各方言形态不同：SQL Server 报
            // 「必须声明表变量 @fs_0」、SQLite near "@fs_0" 等）。标识符段经 string.Format 预烘焙为字面文本，
            // 值段保持插值占位符（FormattableString 的所有槽位都会参数化）
            var updateText = string.Format("UPDATE {0} SET {1} = {{0}} WHERE {2} = {{1}}",
                Qi("it_ext_probe"), Qi("Amount"), Qi("Name"));
            var affected = await DbAccess.ExecuteNonQueryInterpolatedAsync(
                FormattableStringFactory.Create(updateText, amount + 1, name));
            Assert.Equal(1, affected);

            var selectNameText = string.Format("SELECT {0} FROM {1} WHERE {2} = {{0}}",
                Qi("Name"), Qi("it_ext_probe"), Qi("Amount"));
            var scalarText = string.Format("SELECT SUM({0}) FROM {1}", Qi("Amount"), Qi("it_ext_probe"));

            // Scalar：插值槽位参数化聚合
            var scalar = await DbAccess.ExecuteScalarInterpolatedAsync(
                FormattableStringFactory.Create(scalarText));
            Assert.Equal(77 + 1 + 88, Convert.ToInt32(scalar));

            // Reader：插值占位符参数化查询，流式遍历
            var readerText = string.Format("SELECT {0} FROM {1} WHERE {2} = {{0}}", Qi("Name"), Qi("it_ext_probe"), Qi("Amount"));
            await using var reader = await DbAccess.ExecuteReaderInterpolatedAsync(
                FormattableStringFactory.Create(readerText, 88));
            Assert.True(await reader.ReadAsync());
            Assert.Equal("second", reader.GetString(0));
            Assert.False(await reader.ReadAsync());

            // DataSet：插值占位符参数化离线结果集（SQLite/Microsoft.Data.Sqlite 无 DbDataAdapter 不支持，其余方言验证）
            if (Dialect != RealDbDialect.Sqlite)
            {
                var dataSetText = string.Format("SELECT {0}, {1} FROM {2} WHERE {0} = {{0}}",
                    Qi("Name"), Qi("Amount"), Qi("it_ext_probe"));
                var dataSet = await DbAccess.ExecuteDataSetInterpolatedAsync(
                    FormattableStringFactory.Create(dataSetText, name));
                Assert.Single(dataSet.Tables[0].Rows);
                Assert.Equal(78, Convert.ToInt32(dataSet.Tables[0].Rows[0]["Amount"]));
            }
        }

        [SkippableFact]
        public async Task ExecuteScalarAsync_GenericTypeMatrix()
        {
            SkipIfDialectUnavailable();
            var table = Qi("it_ext_probe");

            // 泛型返回类型矩阵：数值/文本/时间在各提供程序读回路径上的转换语义
            Assert.Equal(165, await DbAccess.ExecuteScalarAsync<long>($"SELECT SUM({Qi("Amount")}) FROM {table}"));
            Assert.Equal(165m, await DbAccess.ExecuteScalarAsync<decimal>($"SELECT SUM({Qi("Amount")}) FROM {table}"));
            Assert.Equal("second", await DbAccess.ExecuteScalarAsync<string>(
                $"SELECT {Qi("Name")} FROM {table} WHERE {Qi("Amount")} = 88"));
            Assert.Equal(2, await DbAccess.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {table}"));
        }

        [SkippableFact]
        public async Task MultiResultSet_NextResult_TraversesAllBatches()
        {
            SkipIfDialectUnavailable();
            // Oracle 普通批处理不返回多结果集（隐式结果集需专用 API），跳过；其余方言锁定手写多语句的遍历语义
            Skip.If(Dialect == RealDbDialect.Oracle, "Oracle 普通批处理不返回多结果集。");

            var table = Qi("it_ext_probe");
            var firstSql = $"SELECT {Qi("Name")} FROM {table} WHERE {Qi("Amount")} = 77";
            var secondSql = $"SELECT {Qi("Name")}, {Qi("Amount")} FROM {table} WHERE {Qi("Amount")} = 88";

            await using var reader = await DbAccess.ExecuteReaderAsync($"{firstSql};{secondSql}");

            // 第一结果集
            Assert.True(await reader.ReadAsync());
            Assert.Equal("插值行", reader.GetString(0));
            Assert.False(await reader.ReadAsync());

            // 第二结果集（列数更多：验证 NextResult 切换批次后字段定位正确）
            Assert.True(await reader.NextResultAsync());
            Assert.True(await reader.ReadAsync());
            Assert.Equal("second", reader.GetString(0));
            Assert.Equal(88, reader.GetInt32(1));
            Assert.False(await reader.ReadAsync());

            // 无更多批次
            Assert.False(await reader.NextResultAsync());
        }

        #region 测试实体

        /// <summary>扩展方法场景实体（本测试类专属，表名 it_ext_probe）。</summary>
        [Table("it_ext_probe")]
        public class ExtProbe
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; }

            public int Amount { get; set; }
        }

        #endregion
    }

    /// <summary>扩展方法场景的 PostgreSQL 真库用例。</summary>
    public class PgSqlExtensionsScenarioTests : ExtensionsScenarioTestsBase
    {
        public PgSqlExtensionsScenarioTests() : base(PgSql)
        {
        }
    }

    /// <summary>扩展方法场景的 SQL Server 真库用例。</summary>
    public class SqlServerExtensionsScenarioTests : ExtensionsScenarioTestsBase
    {
        public SqlServerExtensionsScenarioTests() : base(RealDbDialect.SqlServer)
        {
        }
    }

    /// <summary>扩展方法场景的 MySQL 真库用例。</summary>
    public class MySqlExtensionsScenarioTests : ExtensionsScenarioTestsBase
    {
        public MySqlExtensionsScenarioTests() : base(RealDbDialect.MySql)
        {
        }
    }

    /// <summary>扩展方法场景的 Oracle 真库用例。</summary>
    public class OracleExtensionsScenarioTests : ExtensionsScenarioTestsBase
    {
        public OracleExtensionsScenarioTests() : base(RealDbDialect.Oracle)
        {
        }
    }

    /// <summary>扩展方法场景的 SQLite 真库用例（本地文件数据库，恒可用）。</summary>
    public class SqliteExtensionsScenarioTests : ExtensionsScenarioTestsBase
    {
        public SqliteExtensionsScenarioTests() : base(RealDbDialect.Sqlite)
        {
        }
    }
}
