namespace Xbc.DbAccess.MySql
{
    /// <summary>
    /// MySQL 方言。
    /// </summary>
    internal sealed class MySqlDialect : SqlDialectBase
    {
        public static readonly MySqlDialect Instance = new MySqlDialect();

        private MySqlDialect()
        {
        }

        /// <inheritdoc />
        public override ISavepointSqlDialect Savepoint => MySqlSavepointSqlDialect.Instance;

        /// <inheritdoc />
        public override IInsertIdentityDialect InsertIdentity => MySqlInsertIdentityDialect.Instance;

        /// <inheritdoc />
        /// <remarks>MySQL 服务器对每个预编译语句最多支持 65535 个占位符参数。</remarks>
        public override int MaxParameterCount => 65535;

        /// <inheritdoc />
        /// <remarks>
        /// 以单条多语句批模拟重置（单往返）：<c>ROLLBACK</c> 必须位于批首（<c>SET autocommit = 1</c> 会隐式提交活动事务，不能顶替回滚语义），
        /// 其后为字符集与会话变量复位。autocommit 与字符集残留必须复位，前者会让下一个借用者的语句进入未提交事务并被回滚（数据丢失），后者影响文本编码。
        /// </remarks>
        public override string SessionStateResetCommand { get; } =
            "ROLLBACK; SET NAMES DEFAULT; SET SESSION autocommit = 1, SESSION sql_mode = DEFAULT, SESSION time_zone = DEFAULT";

        /// <inheritdoc />
        /// <remarks>反引号引用，标识符中的反引号双写转义，避免提前闭合。</remarks>
        public override string QuoteIdentifier(string identifier)
        {
            return $"`{identifier.Replace("`", "``")}`";
        }

        /// <inheritdoc />
        /// <remarks>MySQL 对单条多值 INSERT 的行数无硬性限制。</remarks>
        public override int MaxRowsPerInsertValues => int.MaxValue;

        /// <inheritdoc />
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
                    return $"HOUR({quotedColumn})";
                case DatePart.Minute:
                    return $"MINUTE({quotedColumn})";
                case DatePart.Second:
                    return $"SECOND({quotedColumn})";
                case DatePart.Date:
                    return $"DATE({quotedColumn})";
                default:
                    throw new ArgumentOutOfRangeException(nameof(part));
            }
        }
    }
}
