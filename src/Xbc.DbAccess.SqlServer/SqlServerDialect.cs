namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 方言。
    /// </summary>
    internal sealed class SqlServerDialect : SqlDialectBase
    {
        public static readonly SqlServerDialect Instance = new SqlServerDialect();

        private SqlServerDialect()
        {
        }

        /// <inheritdoc />
        public override ISavepointSqlDialect Savepoint => SqlServerSavepointSqlDialect.Instance;

        /// <inheritdoc />
        public override IInsertIdentityDialect InsertIdentity => SqlServerInsertIdentityDialect.Instance;

        /// <inheritdoc />
        /// <remarks>引擎上限为 2100（RPC 请求的总参数量，含内部参数），sp_executesql/sp_prepexec 等内部机制会占用少量参数位，
        /// 不预留余量时恰好打满 2100 会报 too many parameters，故取 2090。</remarks>
        public override int MaxParameterCount => 2090;

        /// <inheritdoc />
        /// <remarks>T-SQL 无用户级等价命令，返回 null（禁用回池会话重置）：<c>sp_reset_connection</c> 是驱动内部对象，
        /// 用户显式调用恒报 Msg 208，其复位行为仅由 Microsoft.Data.SqlClient 内置连接池内部触发。
        /// 使用本框架池时会话状态（临时表、SET 选项等）透传给下一借用者，如有残留风险请改用内置池。</remarks>
        public override string SessionStateResetCommand => null;

        /// <inheritdoc />
        /// <remarks>方括号引用，标识符中的 <c>]</c> 转义为 <c>]]</c>，避免提前闭合。</remarks>
        public override string QuoteIdentifier(string identifier)
        {
            return $"[{identifier.Replace("]", "]]")}]";
        }

        /// <inheritdoc />
        /// <remarks>SQL Server 2012（11.0）起支持；版本未知时保守返回 false，由分页模板降级为 ROW_NUMBER 兼容语法。</remarks>
        public override bool SupportsOffsetFetch(DbServerInfo serverInfo)
        {
            if (serverInfo == null || serverInfo.MajorVersion == 0)
                return false;

            return serverInfo.MajorVersion >= 11;
        }

        /// <inheritdoc />
        /// <remarks>表值构造器的硬性限制为 1000 行，超出将报错。</remarks>
        public override int MaxRowsPerInsertValues => 1000;

        /// <inheritdoc />
        /// <remarks>含方括号：'[a-z]' 字符类也是通配符，匹配值中的 '[' 必须转义，防止用户输入注入字符类改变匹配范围。</remarks>
        public override string LikeWildcardCharacters => "%_[";

        /// <inheritdoc />
        /// <remarks>AVG 继承参数的整数类型（AVG(int) 返回 int，1 与 2 的均值为 1 而非 1.5），无条件 CAST 为 DECIMAL(38,6)
        /// 恢复精确均值语义（decimal 列升位无损），与其他方言 AVG 恒返回精确数值的结果一致。</remarks>
        public override string GetAverageFunction(string quotedColumn)
        {
            return $"AVG(CAST({quotedColumn} AS DECIMAL(38,6)))";
        }

        /// <inheritdoc />
        /// <remarks>时/分/秒使用 DATEPART（SQL Server 无独立的 HOUR 等函数），日期截断使用 CAST(col AS DATE)（SQL Server 2008 起支持 DATE 类型）。</remarks>
        public override string GetDatePartFunction(string quotedColumn, DatePart part)
        {
            switch (part)
            {
                case DatePart.Year:
                    return $"YEAR({quotedColumn})";
                case DatePart.Month:
                    return $"MONTH({quotedColumn})";
                case DatePart.Day:
                    return $"DAY({quotedColumn})";
                case DatePart.Hour:
                    return $"DATEPART(HOUR, {quotedColumn})";
                case DatePart.Minute:
                    return $"DATEPART(MINUTE, {quotedColumn})";
                case DatePart.Second:
                    return $"DATEPART(SECOND, {quotedColumn})";
                case DatePart.Date:
                    return $"CAST({quotedColumn} AS DATE)";
                default:
                    throw new ArgumentOutOfRangeException(nameof(part));
            }
        }

        /// <inheritdoc />
        /// <remarks>SQL Server 无标准 LENGTH 函数，使用 LEN；已知边缘差异：LEN 会去除尾随空格（'abc  ' 的 LEN 为 3），C# Length 不去。</remarks>
        public override string GetStringLengthFunction(string quotedColumn)
        {
            return $"LEN({quotedColumn})";
        }
    }
}
