namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite 方言实现。
    /// <para>标识符引用、纯量 SELECT FROM 子句、AVG 聚合表达式、空串语义与 LIMIT 家族的默认取回方式等成员与基类默认实现一致，直接继承；
    /// 表名引用经基类默认实现按 <see cref="SupportsSchema"/>（false）短路为仅表名，同样无需重写。</para>
    /// </summary>
    internal sealed class SqliteDialect : SqlDialectBase
    {
        /// <summary>
        /// 获取 SQLite 方言实例。
        /// </summary>
        public static readonly SqliteDialect Instance = new SqliteDialect();

        private SqliteDialect()
        {
        }

        /// <summary>
        /// 保存点 SQL 方言（无状态单例）。
        /// </summary>
        public override ISavepointSqlDialect Savepoint => SqliteSavepointSqlDialect.Instance;

        /// <summary>
        /// 自增取回方言（无状态单例）。
        /// </summary>
        public override IInsertIdentityDialect InsertIdentity => SqliteInsertIdentityDialect.Instance;

        /// <summary>
        /// 单条 SQL 语句允许的最大参数数量。
        /// </summary>
        /// <remarks>
        /// <para>SQLite 3.32.0 起 SQLITE_MAX_VARIABLE_NUMBER 默认值已提升至 32766，
        /// 本库捆绑的 System.Data.SQLite（>= 1.0.116）自带 SQLite 3.39+，
        /// 引擎版本随包依赖锁定而非运行环境决定，故直接取 32766。</para>
        /// <para>仅当自行替换为 3.32 之前的原生引擎时需注意该上限会降回 999。</para>
        /// </remarks>
        public override int MaxParameterCount => 32766;

        /// <summary>
        /// 是否支持架构（Schema）。SQLite 不支持传统架构，仅通过 ATTACH DATABASE 模拟。
        /// </summary>
        public override bool SupportsSchema => false;

        /// <summary>
        /// 单条多值 INSERT 语句允许的最大行数。
        /// <para>SQLite 的多值 VALUES 在引擎内部按复合 SELECT 处理，受 SQLITE_MAX_COMPOUND_SELECT 限制（编译默认 500），
        /// 超出报 "too many terms in compound SELECT"。</para>
        /// </summary>
        public override int MaxRowsPerInsertValues => 500;

        /// <summary>
        /// 批量插入优先使用"事务内逐条插入 + 命令复用"而非多值 INSERT。
        /// </summary>
        public override bool PreferRowByRowBatchInsert
        {
            get
            {
                // SQLite 为进程内嵌入式引擎，无网络往返可摊薄语句成本：多值 INSERT 的语句准备（prepare）开销随行数
                // 线性增长（500 行 VALUES 单次准备约 11ms），命令复用后逐条单次执行仅约 1µs 量级，实测慢一个数量级以上
                return true;
            }
        }

        /// <summary>
        /// 生成日期部分提取表达式：年/月/日使用 strftime 取对应分量后 CAST 为 INTEGER，日期截断使用 datetime(date(col))。
        /// <para>日期须截断到零时刻文本而非 date(col) 的纯日期文本（理由见 Date 分支内联注释）。</para>
        /// </summary>
        /// <param name="quotedColumn">已引用的列名。</param>
        /// <param name="part">日期部分种类。</param>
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
                    // 归到零时刻文本而非 date(col) 的纯日期文本：DateTime 参数绑定为 'YYYY-MM-DD HH:MM:SS' 的 ISO 文本，
                    // datetime(date(col)) 恰好把列侧截断为同形态零时刻文本，使 =/</> 与零时刻参数的比较全部正确
                    return $"datetime(date({quotedColumn}))";
                default:
                    throw new ArgumentOutOfRangeException(nameof(part));
            }
        }
    }
}
