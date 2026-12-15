using System.Runtime.CompilerServices;
using Xbc.DbAccess.Entity;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// 纯 <see cref="IDbAccess"/> 层的真库用户场景回归：参数化读写往返（ExecuteReader/Scalar/NonQuery）、
    /// 插值参数化防注入、DataSet 结果集、连接作用域内「原生 ADO.NET 连接 + 临时表」混合工作流
    /// （原生命令建表插数 ↔ 框架命令互操作 ↔ FromSql 实体映射链式查询）。
    /// <para>临时表会话可见性依赖「作用域共享同一连接」，是真实业务批处理的标准形态。</para>
    /// </summary>
    public abstract class RawDbAccessScenarioTestsBase : RealDbTestBase
    {
        protected RawDbAccessScenarioTestsBase(RealDbDialect dialect) : base(dialect)
        {
        }

        protected override Type[] EntityTypes => new[] { typeof(RawProduct) };

        /// <summary>临时表名（SQL Server 需 # 前缀，其余方言原生 TEMP 语义）。</summary>
        private string TempTableName => Dialect == RealDbDialect.SqlServer ? "#it_raw_tmp_stock" : "it_raw_tmp_stock";

        /// <summary>方言临时表建表 DDL（会话级临时表，五方言分支）。</summary>
        private string BuildTempTableDdl()
        {
            return Dialect switch
            {
                RealDbDialect.SqlServer => $"CREATE TABLE {TempTableName} ({Qi("Name")} NVARCHAR(50) NOT NULL, {Qi("Amount")} INT NOT NULL)",
                RealDbDialect.MySql => $"CREATE TEMPORARY TABLE {Qi(TempTableName)} ({Qi("Name")} VARCHAR(50) NOT NULL, {Qi("Amount")} INT NOT NULL)",
                RealDbDialect.Oracle => $"CREATE GLOBAL TEMPORARY TABLE {Qi(TempTableName)} ({Qi("Name")} VARCHAR2(50) NOT NULL, {Qi("Amount")} NUMBER(10) NOT NULL) ON COMMIT PRESERVE ROWS",
                _ => $"CREATE TEMP TABLE {Qi(TempTableName)} ({Qi("Name")} TEXT NOT NULL, {Qi("Amount")} INTEGER NOT NULL)"
            };
        }

        /// <summary>Oracle 的全局临时表定义持久存在（跨会话），建表前与用例尾均需容错清理（SQLCODE -942 = 对象不存在）。
        /// 表名以带引号小写形式创建，DROP 必须同样引用（未引用名按大写解析，删除落空会遗留对象）。</summary>
        private async Task DropOracleGttTolerantAsync()
        {
            if (Dialect != RealDbDialect.Oracle)
                return;

            await DbAccess.ExecuteNonQueryAsync(
                $"BEGIN EXECUTE IMMEDIATE 'DROP TABLE {Qi(TempTableName)}'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
        }

        [SkippableFact]
        public async Task ParameterizedRoundTrip_ReaderScalarNonQuery()
        {
            SkipIfDialectUnavailable();
            var entitySet = new EntitySet<RawProduct>(DbAccess);
            await entitySet.InsertRangeAsync(new[]
            {
                new RawProduct { Name = "O'Brien 'Quote'", Price = 10.5m, Stock = 3 },
                new RawProduct { Name = "Dell;--DROP", Price = 20m, Stock = 5 },
                new RawProduct { Name = "华文¥100%", Price = 30.25m, Stock = 7 }
            });

            // 参数化 NonQuery：含引号/分号/注释符/中文特殊字符的值经参数绑定原样落库（结构性防注入语义）
            var affected = await DbAccess.ExecuteNonQueryAsync(
                $"UPDATE {Qi("it_raw_product")} SET {Qi("Price")} = {P("price")} WHERE {Qi("Name")} = {P("name")}",
                new[]
                {
                    DbAccess.CreateParameter("price", 99.9m),
                    DbAccess.CreateParameter("name", "O'Brien 'Quote'")
                });
            Assert.Equal(1, affected);

            // 参数化 Scalar：聚合取值
            var totalStock = await DbAccess.ExecuteScalarAsync<int>(
                $"SELECT SUM({Qi("Stock")}) FROM {Qi("it_raw_product")}");
            Assert.Equal(15, totalStock);

            // 参数化 Reader：手动流式遍历（用户直接消费 ADO.NET 读取器的场景）
            await using var reader = await DbAccess.ExecuteReaderAsync(
                $"SELECT {Qi("Name")}, {Qi("Price")} FROM {Qi("it_raw_product")} WHERE {Qi("Stock")} >= {P("min")} ORDER BY {Qi("Price")}",
                new[] { DbAccess.CreateParameter("min", 4) });
            var names = new List<string>();
            while (await reader.ReadAsync())
                names.Add(reader.GetString(0));

            Assert.Equal(new[] { "Dell;--DROP", "华文¥100%" }, names);
        }

        [SkippableFact]
        public async Task InterpolatedExtensions_ParameterizeInterpolatedValues()
        {
            SkipIfDialectUnavailable();
            var entitySet = new EntitySet<RawProduct>(DbAccess);

            // 插值字符串扩展：字面段（含方言引用的标识符）保持原文，插值槽位自动参数化（值含引号不破坏 SQL）。
            // 标识符段经 string.Format 预烘焙为字面文本（FormattableString 的所有插值槽位都会被参数化，标识符不能进槽位）
            var name = "it's a 'tricky' name";
            await entitySet.InsertAsync(new RawProduct { Name = name, Price = 1m, Stock = 1 });
            var sqlText = string.Format("SELECT COUNT(*) FROM {0} WHERE {1} = {{0}}", Qi("it_raw_product"), Qi("Name"));
            var hit = await DbAccess.ExecuteScalarInterpolatedAsync(FormattableStringFactory.Create(sqlText, name));
            Assert.Equal(1, Convert.ToInt32(hit));
        }

        [SkippableFact]
        public async Task ExecuteDataSet_FillsDataTable()
        {
            SkipIfDialectUnavailable();
            // SQLite（Microsoft.Data.Sqlite）无 DbDataAdapter，ExecuteDataSet 显式不支持
            Skip.If(Dialect == RealDbDialect.Sqlite, "SQLite（Microsoft.Data.Sqlite）不提供 DbDataAdapter，DataSet 系入口不支持。");
            var entitySet = new EntitySet<RawProduct>(DbAccess);
            await entitySet.InsertRangeAsync(new[]
            {
                new RawProduct { Name = "P1", Price = 1m, Stock = 10 },
                new RawProduct { Name = "P2", Price = 2m, Stock = 20 }
            });

            // DataSet/DataTable 适配层（报表/导入导出等需要离线数据集的场景）
            var dataSet = await DbAccess.ExecuteDataSetAsync($"SELECT {Qi("Name")}, {Qi("Stock")} FROM {Qi("it_raw_product")} ORDER BY {Qi("Name")}");

            Assert.Single(dataSet.Tables);
            Assert.Equal(2, dataSet.Tables[0].Rows.Count);
            Assert.Equal("P1", dataSet.Tables[0].Rows[0]["Name"]);
            Assert.Equal(20, Convert.ToInt32(dataSet.Tables[0].Rows[1]["Stock"]));
        }

        [SkippableFact]
        public async Task ConnectionScope_TempTableWorkflow_MixesRawAndFrameworkCommands()
        {
            SkipIfDialectUnavailable();
            var entitySet = new EntitySet<RawProduct>(DbAccess);
            await entitySet.InsertAsync(new RawProduct { Name = "warmup", Price = 1m, Stock = 0 });
            await DropOracleGttTolerantAsync();

            // 临时表名不含 # 前缀时加方言引用；SQL Server # 前缀不加引用符（#it_raw_tmp_stock 为合法未分区名）
            var tempRef = Dialect == RealDbDialect.SqlServer ? TempTableName : Qi(TempTableName);

            // 连接作用域：作用域内所有命令共享同一连接（临时表会话可见性的前提）
            using (var scope = await DbAccess.BeginConnectionScopeAsync())
            {
                // 场景 A：原生 ADO.NET 连接执行临时表操作（用户自持 DbCommand 的批处理形态）
                var rawConnection = ((DbConnectionScope)scope).Connection;
                Assert.NotNull(rawConnection);

                using (var createCmd = rawConnection.CreateCommand())
                {
                    createCmd.CommandText = BuildTempTableDdl();
                    await createCmd.ExecuteNonQueryAsync();
                }

                using (var insertCmd = rawConnection.CreateCommand())
                {
                    // 多值 VALUES 子句仅 PostgreSQL/MySQL/SQLite/SQL Server 支持，Oracle 用 INSERT ALL ... SELECT 1 FROM DUAL 等价写入两行
                    insertCmd.CommandText = Dialect == RealDbDialect.Oracle
                        ? $"INSERT ALL INTO {tempRef} ({Qi("Name")}, {Qi("Amount")}) VALUES ('batch_a', 100) INTO {tempRef} ({Qi("Name")}, {Qi("Amount")}) VALUES ('batch_b', 200) SELECT 1 FROM DUAL"
                        : $"INSERT INTO {tempRef} ({Qi("Name")}, {Qi("Amount")}) VALUES ('batch_a', 100), ('batch_b', 200)";
                    Assert.Equal(2, await insertCmd.ExecuteNonQueryAsync());
                }

                // 场景 B：框架命令在同一作用域内读原生写入的数据（同连接互操作）
                var frameworkRead = await DbAccess.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {tempRef}");
                Assert.Equal(2, frameworkRead);

                // 场景 C：框架参数化写入临时表，原生命令回读（双向互操作）
                Assert.Equal(1, await DbAccess.ExecuteNonQueryAsync(
                    $"INSERT INTO {tempRef} ({Qi("Name")}, {Qi("Amount")}) VALUES ({P("n")}, {P("a")})",
                    new[] { DbAccess.CreateParameter("n", "framework_row"), DbAccess.CreateParameter("a", 300) }));

                using (var readCmd = rawConnection.CreateCommand())
                {
                    readCmd.CommandText = $"SELECT SUM({Qi("Amount")}) FROM {tempRef}";
                    Assert.Equal(600, Convert.ToInt32(await readCmd.ExecuteScalarAsync()));
                }

                // 场景 D：临时表上的实体映射链式查询（FromSql + OrderBy + 投影，批处理中间结果喂给业务查询；
                // 过滤谓词在手写 SQL 内，Where 属 EntitySet 层，FromSql 产物为已过滤源）
                var rows = await DbAccess.FromSql<RawTempRow>($"SELECT {Qi("Name")}, {Qi("Amount")} FROM {tempRef} WHERE {Qi("Amount")} >= 200")
                    .OrderBy(r => r.Amount)
                    .ToListAsync();

                Assert.Equal(2, rows.Count);
                Assert.Equal(new[] { "batch_b", "framework_row" }, rows.Select(r => r.Name));
            }

            // 作用域释放后临时表随会话消亡（非 Oracle 方言）：新连接看不到临时表
            if (Dialect != RealDbDialect.Oracle)
            {
                await Assert.ThrowsAnyAsync<Exception>(() => DbAccess.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {tempRef}"));
            }

            // Oracle 的全局临时表定义持久存在（跨会话），清理定义避免影响下一测试实例
            await DropOracleGttTolerantAsync();
        }

        #region 测试实体

        /// <summary>纯 DbAccess 场景实体（本测试类专属，表名 it_raw_product）。</summary>
        [Table("it_raw_product")]
        public class RawProduct
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; }

            public decimal Price { get; set; }

            public int Stock { get; set; }
        }

        /// <summary>临时表行的实体映射载体（临时表无实体元数据，FromSql 按列名映射）。</summary>
        public class RawTempRow
        {
            public string Name { get; set; }

            public int Amount { get; set; }
        }

        #endregion
    }

    /// <summary>纯 DbAccess 场景的 PostgreSQL 真库用例。</summary>
    public class PgSqlRawDbAccessScenarioTests : RawDbAccessScenarioTestsBase
    {
        public PgSqlRawDbAccessScenarioTests() : base(PgSql)
        {
        }
    }

    /// <summary>纯 DbAccess 场景的 SQL Server 真库用例。</summary>
    public class SqlServerRawDbAccessScenarioTests : RawDbAccessScenarioTestsBase
    {
        public SqlServerRawDbAccessScenarioTests() : base(RealDbDialect.SqlServer)
        {
        }
    }

    /// <summary>纯 DbAccess 场景的 MySQL 真库用例。</summary>
    public class MySqlRawDbAccessScenarioTests : RawDbAccessScenarioTestsBase
    {
        public MySqlRawDbAccessScenarioTests() : base(RealDbDialect.MySql)
        {
        }
    }

    /// <summary>纯 DbAccess 场景的 Oracle 真库用例。</summary>
    public class OracleRawDbAccessScenarioTests : RawDbAccessScenarioTestsBase
    {
        public OracleRawDbAccessScenarioTests() : base(RealDbDialect.Oracle)
        {
        }
    }

    /// <summary>纯 DbAccess 场景的 SQLite 真库用例（本地文件数据库，恒可用）。</summary>
    public class SqliteRawDbAccessScenarioTests : RawDbAccessScenarioTestsBase
    {
        public SqliteRawDbAccessScenarioTests() : base(RealDbDialect.Sqlite)
        {
        }
    }
}
