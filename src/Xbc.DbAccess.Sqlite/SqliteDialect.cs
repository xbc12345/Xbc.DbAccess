namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite 方言。
    /// </summary>
    internal sealed class SqliteDialect : SqlDialectBase
    {
        public static readonly SqliteDialect Instance = new SqliteDialect();

        private SqliteDialect()
        {
        }

        /// <inheritdoc />
        public override ISavepointSqlDialect Savepoint => SqliteSavepointSqlDialect.Instance;

        /// <inheritdoc />
        public override IInsertIdentityDialect InsertIdentity => SqliteInsertIdentityDialect.Instance;

        /// <inheritdoc />
        /// <remarks>SQLite 3.32.0 起 SQLITE_MAX_VARIABLE_NUMBER 默认值已提升至 32766，本库捆绑驱动自带 SQLite 3.39+ 引擎
        /// （System.Data.SQLite >= 1.0.116、Microsoft.Data.Sqlite 10.x），引擎版本随包依赖锁定而非运行环境决定，故直接取 32766。
        /// 自行替换为 3.32 之前的原生引擎时该上限降回 999。</remarks>
        public override int MaxParameterCount => 32766;

        /// <inheritdoc />
        /// <remarks>SQLite 不支持传统架构，仅通过 ATTACH DATABASE 模拟。</remarks>
        public override bool SupportsSchema => false;

        /// <inheritdoc />
        /// <remarks>多值 VALUES 在引擎内部按复合 SELECT 处理，受 SQLITE_MAX_COMPOUND_SELECT 限制（编译默认 500），
        /// 超出报 "too many terms in compound SELECT"。</remarks>
        public override int MaxRowsPerInsertValues => 500;

        /// <inheritdoc />
        /// <remarks>SQLite 为进程内嵌入式引擎，无网络往返可摊薄语句成本：多值 INSERT 的语句准备开销随行数线性增长
        /// （500 行 VALUES 单次准备约 11ms），命令复用后逐条单次执行仅约 1µs 量级，实测慢一个数量级以上。</remarks>
        public override bool PreferRowByRowBatchInsert
        {
            get
            {
                return true;
            }
        }

        /// <inheritdoc />
        /// <remarks>年/月/日/时/分/秒用 strftime 取分量后 CAST 为 INTEGER；Date 归到零时刻文本而非 date(col) 的纯日期文本，
        /// DateTime 参数绑定为 'YYYY-MM-DD HH:MM:SS' 的 ISO 文本，datetime(date(col)) 恰好把列侧截断为同格式零时刻文本，
        /// 使与零时刻参数的等值与范围比较全部正确。</remarks>
        public override string GetDatePartFunction(string quotedColumn, DatePart part)
        {
            switch (part)
            {
                case DatePart.Year:
                    return $"CAST(strftime('%Y', {quotedColumn}) AS INTEGER)";
                case DatePart.Month:
                    return $"CAST(strftime('%m', {quotedColumn}) AS INTEGER)";
                case DatePart.Day:
                    return $"CAST(strftime('%d', {quotedColumn}) AS INTEGER)";
                case DatePart.Hour:
                    return $"CAST(strftime('%H', {quotedColumn}) AS INTEGER)";
                case DatePart.Minute:
                    return $"CAST(strftime('%M', {quotedColumn}) AS INTEGER)";
                case DatePart.Second:
                    return $"CAST(strftime('%S', {quotedColumn}) AS INTEGER)";
                case DatePart.Date:
                    return $"datetime(date({quotedColumn}))";
                default:
                    throw new ArgumentOutOfRangeException(nameof(part));
            }
        }
    }
}
