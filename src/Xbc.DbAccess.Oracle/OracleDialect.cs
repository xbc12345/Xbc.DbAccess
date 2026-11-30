namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle 方言实现。
    /// <para>标识符引用（双引号形态）、架构支持、批量插入策略与 AVG 聚合表达式等成员与基类默认实现一致，直接继承；
    /// 分页子句为 OFFSET/FETCH 形态，与基类默认实现（SQL 标准语法）逐字符一致，同样无需重写。</para>
    /// </summary>
    internal sealed class OracleDialect : SqlDialectBase
    {
        /// <summary>
        /// 获取 Oracle 方言实例。
        /// </summary>
        public static readonly OracleDialect Instance = new OracleDialect();

        private OracleDialect()
        {
        }

        /// <summary>
        /// 保存点 SQL 方言（无状态单例）。
        /// </summary>
        public override ISavepointSqlDialect Savepoint => OracleSavepointSqlDialect.Instance;

        /// <summary>
        /// 自增取回方言（无状态单例）。
        /// </summary>
        public override IInsertIdentityDialect InsertIdentity => OracleInsertIdentityDialect.Instance;

        /// <summary>
        /// 单条 SQL 语句允许的最大参数数量。1000 为 Oracle IN 列表表达式上限（ORA-01795），绑定变量总数的实际上限更高；
        /// 作为通用参数上限取保守值，仅影响批量分批粒度，不影响正确性。
        /// </summary>
        public override int MaxParameterCount => 1000;

        /// <inheritdoc />
        /// <remarks>Oracle 23c 之前不支持无 FROM 的纯量 SELECT，需追加 FROM DUAL。</remarks>
        public override string ScalarSelectFromClause => " FROM DUAL";

        /// <summary>
        /// 是否支持 SQL 标准的 OFFSET/FETCH 分页语法。
        /// <para>Oracle 12c（版本 12.0）起支持；版本未知（null 或未解析）时保守返回 false，
        /// 由 SQL 构建器基类的分页模板降级为 ROW_NUMBER 兼容语法。</para>
        /// </summary>
        /// <param name="serverInfo">数据库服务器版本信息。</param>
        /// <returns>引擎版本 >= 12.0 时返回 true。</returns>
        public override bool SupportsOffsetFetch(DbServerInfo serverInfo)
        {
            // 版本未知（null 或未解析）时保守降级
            if (serverInfo == null || serverInfo.MajorVersion == 0)
                return false;

            // 从 Oracle 12c 开始支持 OFFSET 和 FETCH NEXT（版本 12.0）
            return serverInfo.MajorVersion >= 12;
        }

        /// <summary>
        /// 单条多值 INSERT 语句允许的最大行数。Oracle 23c 之前不支持 <c>VALUES (...), (...)</c> 多值插入语法，
        /// 返回 1 使批量插入退化为逐行的单值 INSERT，保证生成语法合法。
        /// </summary>
        public override int MaxRowsPerInsertValues => 1;

        /// <summary>
        /// Oracle 中零长度字符串即 NULL（无法存储空串），空串判断需退化为纯 NULL 判断。
        /// </summary>
        public override bool TreatsEmptyStringAsNull => true;

        /// <summary>
        /// 生成日期部分提取表达式：年/月/日/时/分/秒使用标准的 EXTRACT(YEAR FROM col) 等，日期截断使用 TRUNC(col)（截断到当日零时刻）。
        /// <para>时/分/秒的 EXTRACT 要求来源为 TIMESTAMP 类型，.NET 的 DateTime 在 Oracle 中映射为 DATE 类型，
        /// 须先 CAST(col AS TIMESTAMP) 再提取（ORA-30076：对 DATE 类型的 HOUR 提取非法）。</para>
        /// <para>Second 部分的 EXTRACT(SECOND FROM ...) 返回含小数秒的值（如 30.5），
        /// 与 C# <see cref="DateTime.Second"/> 的整秒语义分裂（含小数秒的行会命中错误的整秒值），
        /// 包裹 <c>TRUNC(...)</c> 截断为整秒（秒域非负，向零截断与取整等价），
        /// 保持与 SQL Server DATEPART(SECOND)/MySQL SECOND()/SQLite strftime('%S') 的整秒语义一致。</para>
        /// </summary>
        /// <param name="quotedColumn">已引用的列名。</param>
        /// <param name="part">日期部分种类。</param>
        /// <returns>日期部分提取的 SQL 表达式。</returns>
        public override string GetDatePartFunction(string quotedColumn, DatePart part)
        {
            switch (part)
            {
                case DatePart.Year:
                    return $"EXTRACT(YEAR FROM {quotedColumn})";
                case DatePart.Month:
                    return $"EXTRACT(MONTH FROM {quotedColumn})";
                case DatePart.Day:
                    return $"EXTRACT(DAY FROM {quotedColumn})";
                case DatePart.Hour:
                    return $"EXTRACT(HOUR FROM CAST({quotedColumn} AS TIMESTAMP))";
                case DatePart.Minute:
                    return $"EXTRACT(MINUTE FROM CAST({quotedColumn} AS TIMESTAMP))";
                case DatePart.Second:
                    return $"TRUNC(EXTRACT(SECOND FROM CAST({quotedColumn} AS TIMESTAMP)))";
                case DatePart.Date:
                    return $"TRUNC({quotedColumn})";
                default:
                    throw new ArgumentOutOfRangeException(nameof(part));
            }
        }

        /// <inheritdoc />
        /// <remarks>Oracle 的向上取整无 CEILING 拼写，重写为 CEIL；其余函数沿用基类默认拼写与形态。</remarks>
        public override string GetMathFunction(MathFunction function, string quotedColumn, string exponentParameter = null)
        {
            return function == MathFunction.Ceiling
                ? $"CEIL({quotedColumn})"
                : base.GetMathFunction(function, quotedColumn, exponentParameter);
        }
    }
}
