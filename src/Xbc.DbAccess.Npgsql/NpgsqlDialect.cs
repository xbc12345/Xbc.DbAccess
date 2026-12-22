namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL 方言。
    /// </summary>
    internal sealed class NpgsqlDialect : SqlDialectBase
    {
        public static readonly NpgsqlDialect Instance = new NpgsqlDialect();

        private NpgsqlDialect()
        {
        }

        /// <inheritdoc />
        public override ISavepointSqlDialect Savepoint => NpgsqlSavepointSqlDialect.Instance;

        /// <inheritdoc />
        public override IInsertIdentityDialect InsertIdentity => NpgsqlInsertIdentityDialect.Instance;

        /// <inheritdoc />
        /// <remarks>Npgsql 驱动受 Bind 消息中 Int16 编码限制，实际最大参数数量为 32767。</remarks>
        public override int MaxParameterCount => 32767;

        /// <inheritdoc />
        /// <remarks>回池时执行 <c>DISCARD ALL</c>，一次性复位会话变量、游标、临时表、准备语句、NOTIFY 监听与会话授权。</remarks>
        public override string SessionStateResetCommand => "DISCARD ALL";

        /// <inheritdoc />
        /// <remarks>PostgreSQL 对单条多值 INSERT 的行数无硬性限制。</remarks>
        public override int MaxRowsPerInsertValues => int.MaxValue;

        /// <inheritdoc />
        /// <remarks>EXTRACT 返回 numeric，与整数参数比较时由引擎隐式转换；Second 部分返回含小数秒的 numeric（如 30.5），
        /// 与 C# <see cref="DateTime.Second"/> 的整秒语义分裂，包裹 <c>FLOOR</c> 截断为整秒，保持各方言整秒语义一致。</remarks>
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
                    return $"EXTRACT(HOUR FROM {quotedColumn})";
                case DatePart.Minute:
                    return $"EXTRACT(MINUTE FROM {quotedColumn})";
                case DatePart.Second:
                    return $"FLOOR(EXTRACT(SECOND FROM {quotedColumn}))";
                case DatePart.Date:
                    return $"CAST({quotedColumn} AS date)";
                default:
                    throw new ArgumentOutOfRangeException(nameof(part));
            }
        }
    }
}
