namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle 方言。
    /// </summary>
    internal sealed class OracleDialect : SqlDialectBase
    {
        public static readonly OracleDialect Instance = new OracleDialect();

        private OracleDialect()
        {
        }

        /// <inheritdoc />
        public override ISavepointSqlDialect Savepoint => OracleSavepointSqlDialect.Instance;

        /// <inheritdoc />
        public override IInsertIdentityDialect InsertIdentity => OracleInsertIdentityDialect.Instance;

        /// <inheritdoc />
        /// <remarks>1000 为 Oracle IN 列表表达式上限（ORA-01795），绑定变量总数的实际上限更高；作为通用参数上限取保守值，仅影响批量分批粒度，不影响正确性。</remarks>
        public override int MaxParameterCount => 1000;

        /// <inheritdoc />
        /// <remarks>Oracle 23c 之前不支持无 FROM 的纯量 SELECT，需追加 FROM DUAL。</remarks>
        public override string ScalarSelectFromClause => " FROM DUAL";

        /// <inheritdoc />
        /// <remarks>Oracle 12c 起支持；版本未知时保守返回 false，由分页模板降级为 ROW_NUMBER 兼容语法。</remarks>
        public override bool SupportsOffsetFetch(DbServerInfo serverInfo)
        {
            if (serverInfo == null || serverInfo.MajorVersion == 0)
                return false;

            return serverInfo.MajorVersion >= 12;
        }

        /// <inheritdoc />
        /// <remarks>Oracle 23c 之前不支持 VALUES (...), (...) 多值插入语法，返回 1 使批量插入退化为逐行单值 INSERT，保证生成语法合法。</remarks>
        public override int MaxRowsPerInsertValues => 1;

        /// <inheritdoc />
        /// <remarks>Oracle 中零长度字符串即 NULL（无法存储空串），空串判断退化为纯 NULL 判断。</remarks>
        public override bool TreatsEmptyStringAsNull => true;

        /// <inheritdoc />
        /// <remarks>时/分/秒的 EXTRACT 要求 TIMESTAMP 来源，.NET 的 DateTime 在 Oracle 中映射为 DATE，
        /// 须先 CAST(col AS TIMESTAMP) 再提取（对 DATE 类型提取 HOUR 非法，报 ORA-30076）；Second 部分含小数秒，
        /// 包裹 <c>TRUNC</c> 截断为整秒，保持各方言整秒语义一致。</remarks>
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
        /// <remarks>Oracle 的向上取整无 CEILING 拼写，重写为 CEIL；其余函数沿用基类默认拼写与表达式结构。</remarks>
        public override string GetMathFunction(MathFunction function, string quotedColumn, string exponentParameter = null)
        {
            return function == MathFunction.Ceiling
                ? $"CEIL({quotedColumn})"
                : base.GetMathFunction(function, quotedColumn, exponentParameter);
        }
    }
}
