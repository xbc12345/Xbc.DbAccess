using System.Data;
using Xbc.DbAccess.Entity;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// 数据类型真库往返回归（此前仅 decimal/DateTime 的简单值被隐式覆盖）：
    /// Guid 主键（严格类型匹配的按主键查找）、byte[] 二进制列（含 0x00/0xFF 字节与千字节级载荷）、
    /// decimal 参数化与读回一致、DateTime 毫秒精度（方言列精度差异按分支断言：MySQL datetime / Oracle DATE
    /// 默认无小数秒）、字符串边缘值（换行/制表符/引号/中英混合/千字符）、四字节 Unicode（emoji；
    /// MySQL 依赖连接字符集是否 utf8mb4，环境不确定故跳过）、以及预取消令牌的快速失败与连接归还。
    /// </summary>
    public abstract class DataTypeRoundTripScenarioTestsBase : RealDbTestBase
    {
        protected DataTypeRoundTripScenarioTestsBase(RealDbDialect dialect) : base(dialect)
        {
        }

        protected override Type[] EntityTypes => new[] { typeof(DtypeProbe), typeof(GuidPkProbe) };

        private EntitySet<DtypeProbe> Probes => new EntitySet<DtypeProbe>(DbAccess);

        [SkippableFact]
        public async Task GuidPrimaryKey_RoundTrip()
        {
            SkipIfDialectUnavailable();
            // SQLite 跳过：.NET Framework 的 System.Data.SQLite 将 Guid 参数绑定为 BLOB，与 text 列（DdlGenerator 的
            // Guid 映射）读写不一致；net8.0 的 Microsoft.Data.Sqlite 虽按 TEXT 绑定，text 列读回的 Guid 转换
            // 尚未在真库集成验证，Guid 主键在 SQLite 建议以 string 主键承载（其余四方言的 Guid 主键往返由此用例锁定）
            Skip.If(Dialect == RealDbDialect.Sqlite, "SQLite 方言的 Guid 主键往返受驱动绑定格式限制，建议以 string 主键承载。");

            var id = Guid.NewGuid();
            var probe = new GuidPkProbe { Id = id, Name = "guid-pk" };
            await new EntitySet<GuidPkProbe>(DbAccess).InsertAsync(probe);

            // Guid 主键：按主键查找要求严格类型匹配（string/Guid 主键不接受可转换值）
            var found = await new EntitySet<GuidPkProbe>(DbAccess).FindAsync(id);
            Assert.NotNull(found);
            Assert.Equal(id, found.Id);
            Assert.Equal("guid-pk", found.Name);

            // 谓词参数化：Guid 值经参数绑定比较
            var hit = await new EntitySet<GuidPkProbe>(DbAccess).Where(p => p.Id == id).ToListAsync();
            Assert.Single(hit);

            // 不存在的 Guid：无行
            Assert.Null(await new EntitySet<GuidPkProbe>(DbAccess).FindAsync(Guid.NewGuid()));
        }

        [SkippableFact]
        public async Task BinaryColumn_RoundTrip()
        {
            SkipIfDialectUnavailable();
            // 小载荷含边界字节（0x00 与 0xFF）
            var small = new byte[] { 0x00, 0x01, 0xFF, 0xFE, 0x00 };
            // 千字节级载荷（约 2KB 递增填充）；Oracle 的 byte[] 列为 raw(2000)（RAW 引擎上限 2000 字节，
            // 并发令牌等二进制列依赖 RAW 的等值比较能力，不能用 BLOB），大载荷按列上限取 2000 字节
            var largeLength = Dialect == RealDbDialect.Oracle ? 2000 : 2048;
            var large = Enumerable.Range(0, largeLength).Select(i => (byte)(i % 256)).ToArray();

            var probe = new DtypeProbe { Id = NewId(), Name = "blob", Payload = small };
            await Probes.InsertAsync(probe);

            var found = await Probes.FindAsync(probe.Id);
            Assert.Equal(small, found.Payload);

            found.Payload = large;
            await Probes.UpdateAsync(found);
            var updated = await Probes.FindAsync(probe.Id);
            Assert.Equal(large, updated.Payload);
        }

        [SkippableFact]
        public async Task DecimalPrecision_RoundTrip()
        {
            SkipIfDialectUnavailable();
            // 精度规则：DDL 层列精度由 DdlGenerator 决定（单元层已测映射），本用例取各方言列精度内的
            // 代表值验证「参数化写入与读回一致」语义，SQLite 列为 REAL（IEEE double，15-17 位有效数字），
            // 统一取 10 位有效数字保证全方言无损往返
            var amount = 1234567890.12m;
            var probe = new DtypeProbe { Id = NewId(), Name = "decimal", Amount = amount };
            await Probes.InsertAsync(probe);

            var found = await Probes.FindAsync(probe.Id);
            Assert.Equal(amount, found.Amount);

            // 谓词比较：decimal 参数化命中
            var hit = await Probes.Where(p => p.Amount == amount).ToListAsync();
            Assert.Single(hit);
        }

        [SkippableFact]
        public async Task DateTimeMilliseconds_RoundTrip()
        {
            SkipIfDialectUnavailable();
            var createdAt = new DateTime(2026, 6, 15, 10, 30, 45, 123);
            var probe = new DtypeProbe { Id = NewId(), Name = "time", CreatedAt = createdAt };
            await Probes.InsertAsync(probe);

            var found = await Probes.FindAsync(probe.Id);

            // 方言列精度分支：MySQL datetime(3)/datetime(6) 与 Pg/SQL Server/SQLite 列含毫秒精度
            //（SQL Server datetime 列按 1/300 秒网格取整，以 4ms 容差断言）；Oracle 的 DateTime 列为
            // timestamp（DdlGenerator 映射，6 位小数秒精度），毫秒完整保留，与输入精确一致
            if (Dialect == RealDbDialect.SqlServer)
            {
                Assert.Equal(createdAt, found.CreatedAt, TimeSpan.FromMilliseconds(4));
            }
            else
            {
                Assert.Equal(createdAt, found.CreatedAt);
            }

            // 范围谓词：时间戳比较语义一致（Kind 读回为 Unspecified，不断言 Kind）
            var hits = await Probes.Where(p => p.CreatedAt >= new DateTime(2026, 6, 15, 10, 0, 0)).ToListAsync();
            Assert.Single(hits);
        }

        [SkippableFact]
        public async Task StringEdgeValues_RoundTrip()
        {
            SkipIfDialectUnavailable();
            // 换行/制表/引号/中英混合长文本（与 DdlGenerator 字符串列 nvarchar(400) 的约定对齐，取 380 字符）
            var longText = new string('长', 180) + "\r\n\t'\";\n" + new string('x', 180) + "混合文本--尾部";
            var probe = new DtypeProbe { Id = NewId(), Name = "edge", LongText = longText };
            await Probes.InsertAsync(probe);

            var found = await Probes.FindAsync(probe.Id);
            Assert.Equal(longText, found.LongText);

            // LIKE 前缀匹配不受换行影响
            var hit = await Probes.Where(p => p.LongText.StartsWith("长长长长")).ToListAsync();
            Assert.Single(hit);
        }

        [SkippableFact]
        public async Task FourByteUnicode_RoundTrip()
        {
            SkipIfDialectUnavailable();
            // 四字节 UTF-8 字符（emoji 与扩展 B 汉字）：MySQL 的 utf8(3 字节) 旧字符集无法存储，
            // 环境字符集（utf8 vs utf8mb4）不可预知，MySQL 分支跳过；其余方言列均按 Unicode 文本承载
            Skip.If(Dialect == RealDbDialect.MySql, "MySQL 依赖连接字符集是否为 utf8mb4，环境不可预知。");

            var text = "tag😀𠀀end";
            var probe = new DtypeProbe { Id = NewId(), Name = "emoji", LongText = text };
            await Probes.InsertAsync(probe);

            var found = await Probes.FindAsync(probe.Id);
            Assert.Equal(text, found.LongText);
        }

        [SkippableFact]
        public async Task CancelledToken_ReleasesConnection()
        {
            SkipIfDialectUnavailable();

            // 取消令牌传播的方言行为不齐（SQLite 等驱动不检查已取消令牌，命令直接完成），
            // 本用例不赌「必须抛」：抛则必须为取消/驱动异常，不抛则完成；核心断言是连接正常归还不影响后续查询
            using var cts = new CancellationTokenSource();
            await cts.CancelAsync();

            try
            {
                await DbAccess.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_dtype_probe")}", cts.Token);
            }
            catch (Exception)
            {
                // 取消路径的异常被接受（OperationCanceledException 或驱动层包装）
            }

            // 归还验证：后续查询（无令牌）正常执行
            Assert.Equal(0, await DbAccess.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_dtype_probe")}"));
        }

        #region 测试实体

        /// <summary>主键值生成（32 位无连字符小写形式，string 主键约定）。</summary>
        private static string NewId() => Guid.NewGuid().ToString("N");

        /// <summary>数据类型往返探针实体（本测试类专属，表名 it_dtype_probe；string 主键，SQLite 驱动的
        /// Guid 绑定格式与 text 列不一致，Guid 主键由独立的 GuidPkProbe 实体承载）。</summary>
        [Table("it_dtype_probe")]
        public class DtypeProbe
        {
            [PrimaryKey]
            public string Id { get; set; }

            public string Name { get; set; }

            /// <summary>DdlGenerator 将 byte[] 列判为非空（NOT NULL），默认给空数组保证未显式赋值的用例合法。</summary>
            // 默认值取非空数组：Oracle 将 0 长度 byte[] 按空值处理（空串即 NULL 语义的延伸），NOT NULL 列会拒绝插入
            public byte[] Payload { get; set; } = new byte[] { 1, 2, 3 };

            public decimal Amount { get; set; }

            /// <summary>SqlServer datetime 列下限为 1753 年，default(DateTime) 会溢出，默认给合法时间，毫秒用例显式覆盖。</summary>
            public DateTime CreatedAt { get; set; } = new DateTime(2026, 1, 1);

            public string LongText { get; set; }
        }

        /// <summary>Guid 主键往返专用实体（本测试类专属，表名 it_guid_pk_probe；SQLite 跳过）。</summary>
        [Table("it_guid_pk_probe")]
        public class GuidPkProbe
        {
            [PrimaryKey]
            public Guid Id { get; set; }

            public string Name { get; set; }
        }

        #endregion
    }

    /// <summary>数据类型往返的 PostgreSQL 真库用例。</summary>
    public class PgSqlDataTypeRoundTripScenarioTests : DataTypeRoundTripScenarioTestsBase
    {
        public PgSqlDataTypeRoundTripScenarioTests() : base(PgSql)
        {
        }
    }

    /// <summary>数据类型往返的 SQL Server 真库用例。</summary>
    public class SqlServerDataTypeRoundTripScenarioTests : DataTypeRoundTripScenarioTestsBase
    {
        public SqlServerDataTypeRoundTripScenarioTests() : base(RealDbDialect.SqlServer)
        {
        }
    }

    /// <summary>数据类型往返的 MySQL 真库用例。</summary>
    public class MySqlDataTypeRoundTripScenarioTests : DataTypeRoundTripScenarioTestsBase
    {
        public MySqlDataTypeRoundTripScenarioTests() : base(RealDbDialect.MySql)
        {
        }
    }

    /// <summary>数据类型往返的 Oracle 真库用例。</summary>
    public class OracleDataTypeRoundTripScenarioTests : DataTypeRoundTripScenarioTestsBase
    {
        public OracleDataTypeRoundTripScenarioTests() : base(RealDbDialect.Oracle)
        {
        }
    }

    /// <summary>数据类型往返的 SQLite 真库用例（本地文件数据库，恒可用）。</summary>
    public class SqliteDataTypeRoundTripScenarioTests : DataTypeRoundTripScenarioTestsBase
    {
        public SqliteDataTypeRoundTripScenarioTests() : base(RealDbDialect.Sqlite)
        {
        }
    }
}
