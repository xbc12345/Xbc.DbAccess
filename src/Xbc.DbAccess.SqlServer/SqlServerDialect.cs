namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 方言实现。
    /// <para>架构支持、批量插入策略、纯量 SELECT FROM 子句、空串语义等成员与基类默认实现一致，直接继承；
    /// 分页子句为 OFFSET/FETCH 形态，与基类默认实现（SQL 标准语法）逐字符一致，同样无需重写。</para>
    /// </summary>
    internal sealed class SqlServerDialect : SqlDialectBase
    {
        /// <summary>
        /// 获取 SQL Server 方言实例。
        /// </summary>
        public static readonly SqlServerDialect Instance = new SqlServerDialect();

        private SqlServerDialect()
        {
        }

        /// <summary>
        /// 保存点 SQL 方言（无状态单例）。
        /// </summary>
        public override ISavepointSqlDialect Savepoint => SqlSavepointSqlDialect.Instance;

        /// <summary>
        /// 自增取回方言（无状态单例）。
        /// </summary>
        public override IInsertIdentityDialect InsertIdentity => SqlServerInsertIdentityDialect.Instance;

        /// <summary>
        /// 单条 SQL 语句允许的最大参数数量。
        /// <para>引擎上限为 2100（RPC 请求的总参数量，含内部参数），sp_executesql/sp_prepexec 等内部机制会占用少量参数位，
        /// 不预留余量时恰好打满 2100 会报 too many parameters。</para>
        /// </summary>
        public override int MaxParameterCount => 2090;

        /// <summary>
        /// 会话状态重置命令：T-SQL 无用户级等价命令，返回 null（禁用回池会话重置）。
        /// <para><c>sp_reset_connection</c> 是驱动内部对象，用户 T-SQL 显式调用恒报 Msg 208，导致每条连接归还即被销毁、池复用完全失效；
        /// 其复位行为仅由 Microsoft.Data.SqlClient 内置连接池内部触发。</para>
        /// <para>使用本框架池时会话状态（临时表、SET 选项等）透传给下一借用者，如有残留风险请改用内置池。</para>
        /// </summary>
        public override string SessionStateResetCommand => null;

        /// <summary>
        /// 引用标识符（表名、列名等）。标识符中的 <c>]</c> 会被转义为 <c>]]</c>，避免提前闭合。
        /// </summary>
        /// <param name="identifier">要引用的标识符。</param>
        /// <returns>引用后的标识符。</returns>
        public override string QuoteIdentifier(string identifier)
        {
            return $"[{identifier.Replace("]", "]]")}]";
        }

        /// <summary>
        /// 是否支持 SQL 标准的 OFFSET/FETCH 分页语法。
        /// <para>SQL Server 2012（版本 11.0）起支持；版本未知（null 或未解析）时保守返回 false，
        /// 由 SQL 构建器基类的分页模板降级为 ROW_NUMBER 兼容语法。</para>
        /// </summary>
        /// <param name="serverInfo">数据库服务器版本信息。</param>
        /// <returns>引擎版本 >= 11.0 时返回 true。</returns>
        public override bool SupportsOffsetFetch(DbServerInfo serverInfo)
        {
            // 版本未知（null 或未解析）时保守降级
            if (serverInfo == null || serverInfo.MajorVersion == 0)
                return false;

            // 从 SQL Server 2012 开始支持 OFFSET 和 FETCH NEXT（版本 11.0）
            return serverInfo.MajorVersion >= 11;
        }

        /// <summary>
        /// 单条多值 INSERT 语句允许的最大行数。表值构造器的硬性限制为 1000 行，超出将报错。
        /// </summary>
        public override int MaxRowsPerInsertValues => 1000;

        /// <summary>
        /// LIKE 通配符字符集含方括号：'[a-z]' 字符类也是通配符，匹配值中的 '[' 必须转义，防止用户输入注入字符类改变匹配范围。
        /// </summary>
        public override string LikeWildcardCharacters => "%_[";

        /// <summary>
        /// 生成数值列的 AVG 聚合表达式。
        /// <para>SQL Server 的 AVG 继承参数的整数类型（引擎行为：AVG(int) 返回 int，1 与 2 的均值为 1 而非 1.5），
        /// 无条件 CAST 为 DECIMAL(38,6) 恢复精确均值语义：decimal 列升位 DECIMAL(38,6) 无损（默认精度低于 38），
        /// 与其余方言（AVG 恒返回精确数值）的结果语义对齐。</para>
        /// </summary>
        /// <param name="quotedColumn">已引用的列名。</param>
        /// <returns>AVG 聚合表达式。</returns>
        public override string GetAverageFunction(string quotedColumn)
        {
            return $"AVG(CAST({quotedColumn} AS DECIMAL(38,6)))";
        }

        /// <summary>
        /// 生成日期部分提取表达式：年/月/日使用 YEAR/MONTH/DAY 函数，时/分/秒使用 DATEPART（SQL Server 无独立的 HOUR 等函数），
        /// 日期截断使用 CAST(col AS DATE)（SQL Server 2008 起支持 DATE 类型）。
        /// </summary>
        /// <param name="quotedColumn">已引用的列名。</param>
        /// <param name="part">日期部分种类。</param>
        /// <returns>日期部分提取的 SQL 表达式。</returns>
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

        /// <summary>
        /// 字符串长度提取函数：SQL Server 无标准 LENGTH 函数，使用 LEN。
        /// 已知边缘差异：LEN 会去除尾随空格（'abc  ' 的 LEN 为 3），C# Length 不去。
        /// </summary>
        public override string GetStringLengthFunction(string quotedColumn)
        {
            return $"LEN({quotedColumn})";
        }
    }
}
