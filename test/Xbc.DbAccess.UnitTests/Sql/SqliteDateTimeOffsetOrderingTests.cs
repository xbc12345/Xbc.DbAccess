using Xbc.DbAccess.Entity;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// SQLite DateTimeOffset 混合偏移排序回归测试。
    /// <para>SqliteParameterBuilder 将 DateTimeOffset 参数统一为 UTC ISO 文本（'2026-01-01 12:00:00.0000000Z'）；
    /// 列以 TEXT 存储，ORDER BY 按文本字典序比较，TEXT 字典序即时间序，混合偏移不错序——
    /// 若保留本地偏移（如 -05:00 值落库为 '2026-01-01 07:00:00.0000000-05:00'），
    /// 字典序将由「墙上时间+偏移文本」决定，与真实时间序（UTC 时刻）不符。</para>
    /// <para>读回经 DateTimeOffset.Parse 解析为 offset=0（时刻正确，原偏移信息不保留，排序域正确优先于偏移信息保留）。</para>
    /// </summary>
    public class SqliteDateTimeOffsetOrderingTests : EntityTestBase
    {
        #region 测试实体

        [XbcDbEntity.Table("DtoSortRows")]
        public class DtoSortRow
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Tag { get; set; }

            public DateTimeOffset OccurredAt { get; set; }
        }

        #endregion

        protected override async Task InitializeDatabaseAsync()
        {
            // SQLite 无原生 DateTimeOffset 类型，列以 TEXT 存储（框架读路径按文本解析为 DateTimeOffset，
            // UTC 统一文本解析为 offset=0，时刻正确）
            await DbAccess.ExecuteNonQueryAsync(@"
                CREATE TABLE DtoSortRows (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Tag TEXT NOT NULL,
                    OccurredAt TEXT NOT NULL
                );
            ");
        }

        [Fact]
        public async Task Insert_DateTimeOffset_参数绑定统一为UTC文本()
        {
            // 佐证 SqliteParameterBuilder：同一 UTC 时刻（2026-01-01T12:00:00Z）以 -05:00 偏移写入，
            // 落库为 UTC 时刻文本（'2026-01-01 12:00:00.0000000Z'）而非本地墙上时间文本，
            // 混合偏移下 TEXT 字典序即时间序
            var value = new DateTimeOffset(2026, 1, 1, 7, 0, 0, TimeSpan.FromHours(-5)); // UTC 2026-01-01T12:00:00Z
            await DbAccess.Set<DtoSortRow>().InsertAsync(new DtoSortRow { Tag = "减5", OccurredAt = value });

            var stored = (string)await DbAccess.ExecuteScalarAsync("SELECT OccurredAt FROM DtoSortRows");

            Assert.Equal("2026-01-01 12:00:00.0000000Z", stored);
        }

        [Fact]
        public async Task OrderBy_混合偏移_按UTC时间序返回()
        {
            // 同一 UTC 时刻（2026-01-01T12:00:00Z）的两种偏移 + 一个更晚的时刻（UTC 17:00Z）：
            // 落库均为 UTC 文本，'2026-01-01 12:00:00.0000000Z' × 2（同刻并列最早）与
            // '2026-01-01 17:00:00.0000000Z'（更晚），字典序即时间序
            var plus8 = new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.FromHours(8));               // UTC 12:00Z
            var minus5SameInstant = new DateTimeOffset(2026, 1, 1, 7, 0, 0, TimeSpan.FromHours(-5));  // UTC 12:00Z（与 plus8 同一时刻）
            var minus5Later = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(-5));       // UTC 17:00Z（更晚）

            await DbAccess.Set<DtoSortRow>().InsertAsync(new DtoSortRow { Tag = "同刻加8", OccurredAt = plus8 });
            await DbAccess.Set<DtoSortRow>().InsertAsync(new DtoSortRow { Tag = "同刻减5", OccurredAt = minus5SameInstant });
            await DbAccess.Set<DtoSortRow>().InsertAsync(new DtoSortRow { Tag = "后刻减5", OccurredAt = minus5Later });

            var rows = await DbAccess.FromSql<DtoSortRow>("SELECT * FROM DtoSortRows")
                .OrderBy(r => r.OccurredAt)
                .ToListAsync();

            // 修正后语义：混合偏移按 UTC 时间序返回，同刻两行（文本相同，先后顺序稳定按插入序）居首，
            // 更晚的 后刻减5 排在最后，不再出现 utc 17:00Z 排在 utc 12:00Z 之前的错序
            var tags = rows.Select(r => r.Tag).ToArray();
            Assert.Equal("后刻减5", tags[2]);
            Assert.Contains("同刻加8", tags.Take(2));
            Assert.Contains("同刻减5", tags.Take(2));

            // 时间序不变量：相邻行 UTC 时刻非降
            Assert.True(rows[0].OccurredAt.UtcDateTime <= rows[1].OccurredAt.UtcDateTime);
            Assert.True(rows[1].OccurredAt.UtcDateTime < rows[2].OccurredAt.UtcDateTime);

            // 时刻往返一致；偏移信息不保留（UTC 统一，读回 offset=0，排序域正确优先）
            Assert.Equal(minus5Later.UtcDateTime, rows[2].OccurredAt.UtcDateTime);
            Assert.Equal(TimeSpan.Zero, rows[2].OccurredAt.Offset);
        }

        [Fact]
        public async Task OrderBy_单一偏移_字典序与时间序一致()
        {
            // 对照：同偏移（+08:00）数据经 UTC 统一后字典序与时间序一致，证明错序为混合偏移下保留本地偏移文本特有
            var early = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.FromHours(8));
            var late = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.FromHours(8));

            await DbAccess.Set<DtoSortRow>().InsertAsync(new DtoSortRow { Tag = "三月", OccurredAt = early });
            await DbAccess.Set<DtoSortRow>().InsertAsync(new DtoSortRow { Tag = "十二月", OccurredAt = late });

            var rows = await DbAccess.FromSql<DtoSortRow>("SELECT * FROM DtoSortRows")
                .OrderBy(r => r.OccurredAt)
                .ToListAsync();

            Assert.Equal(new[] { "三月", "十二月" }, rows.Select(r => r.Tag).ToArray());
        }
    }
}
