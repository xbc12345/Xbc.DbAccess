using Xbc.DbAccess.Entity;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// Npgsql bulk COPY 对 Kind=Utc DateTime 的真库回归：
    /// 实体 DateTime 属性值为 DateTime.UtcNow（Kind=Utc）时，Npgsql 原生 bulk 路径（COPY BINARY）若按值的
    /// 运行时类型映射为不带时区的 timestamp，会被 Npgsql 6+ 拒绝（Kind=Utc 不允许写 timestamp without time zone），
    /// 而同实体的单条参数化 InsertAsync 路径由提供程序按 Kind=Utc 推断为 timestamptz 参数、
    /// 经服务端隐式类型转换写入 timestamp without time zone 列成功。
    /// 当前 bulk 写入点按值 Kind 分流（Kind=Utc → timestamptz，与单条路径语义对齐），两条写入路径行为一致，
    /// Kind=Utc 真库写入成功且往返一致。
    /// 表列类型 timestamp without time zone，与框架常规建表（DdlGenerator 的 DateTime 映射）一致。
    /// </summary>
    public class NpgsqlBulkInsertKindUtcDefectTests : RealDbTestBase
    {
        public NpgsqlBulkInsertKindUtcDefectTests()
            : base(PgSql)
        {
        }

        protected override Type[] EntityTypes => new[] { typeof(BulkUtcLog) };

        [SkippableFact]
        public async Task BulkInsert_UtcDateTime_SucceedsAndRoundTrips()
        {
            SkipIfDialectUnavailable();

            var entitySet = new EntitySet<BulkUtcLog>(DbAccess);
            var log = new BulkUtcLog { Message = "utc_bulk", CreatedAt = DateTime.UtcNow };

            // COPY 写入点按值 Kind 分流，Kind=Utc 写 timestamptz（与单条参数化路径提供程序按 Kind
            // 推断的语义对齐），经服务端写 timestamp without time zone 列成功，两条写入路径行为一致
            var inserted = await entitySet.BulkInsertAsync(new[] { log });

            Assert.Equal(1, inserted);
            Assert.Equal(1, await DbAccess.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_bulk_utc_log")}"));

            // 往返一致：bulk 写入的 Kind=Utc 时刻读回后时刻相同（bulk 路径自增列不回填，经查询读回而非 FindAsync；
            // PG timestamp 精度为微秒，DateTime.UtcNow 的 100 纳秒位写入时被驱动截断，按微秒精度比较时刻）
            var rows = await DbAccess.FromSql<BulkUtcLog>($"SELECT * FROM {Qi("it_bulk_utc_log")}").ToListAsync();
            var stored = Assert.Single(rows);
            Assert.Equal(log.CreatedAt.Ticks / 10, stored.CreatedAt.Ticks / 10);
        }

        [SkippableFact]
        public async Task SingleInsert_UtcDateTime_Succeeds()
        {
            SkipIfDialectUnavailable();

            var entitySet = new EntitySet<BulkUtcLog>(DbAccess);
            var log = new BulkUtcLog { Message = "utc_single", CreatedAt = DateTime.UtcNow };

            // 单条参数化路径：Kind=Utc 由提供程序推断为 timestamptz 参数，服务端隐式转换写 timestamp 列成功
            await entitySet.InsertAsync(log);

            Assert.Equal(1, await DbAccess.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_bulk_utc_log")}"));
            Assert.NotNull(await entitySet.FindAsync(log.Id));
        }

        [SkippableFact]
        public async Task BulkInsert_LocalDateTime_Succeeds()
        {
            SkipIfDialectUnavailable();

            // 对照：Kind=Local 的 DateTime 经 COPY 写 timestamp 列成功，证明失败源于 Kind=Utc 而非 DateTime 列本身
            var entitySet = new EntitySet<BulkUtcLog>(DbAccess);
            var logs = new[] { new BulkUtcLog { Message = "local_bulk", CreatedAt = DateTime.Now } };

            var inserted = await entitySet.BulkInsertAsync(logs);

            Assert.Equal(1, inserted);
            Assert.Equal(1, await DbAccess.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Qi("it_bulk_utc_log")}"));
        }

        #region 测试实体

        /// <summary>Kind=Utc DateTime 的 bulk 回归实体（本测试类专属，表名 it_bulk_utc_log）。</summary>
        [Table("it_bulk_utc_log")]
        public class BulkUtcLog
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Message { get; set; }

            // 建表列类型 timestamp without time zone（DdlGenerator 的 DateTime 映射，无时区标记）
            public DateTime CreatedAt { get; set; }
        }

        #endregion
    }
}
