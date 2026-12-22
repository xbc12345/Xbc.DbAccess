namespace Xbc.DbAccess
{
    /// <summary>
    /// <see cref="ISqlDialect"/> 的内部计算扩展，承载多值 INSERT 的分批决策。
    /// </summary>
    internal static class SqlDialectExtensions
    {
        /// <summary>
        /// 计算多值插入每批最大行数，取参数数量上限除以每行参数数的商与单语句 VALUES 行数上限的较小值，至少为 1。
        /// </summary>
        /// <param name="sqlDialect">SQL 方言。</param>
        /// <param name="parameterCountPerRow">每行参数数（即插入列数）。</param>
        internal static int GetMaxRowsPerInsertBatch(this ISqlDialect sqlDialect, int parameterCountPerRow)
        {
            int maxRowsPerBatch = parameterCountPerRow > 0
                ? sqlDialect.MaxParameterCount / parameterCountPerRow
                : int.MaxValue;

            // 单语句 VALUES 行数硬限制（如 SQL Server 1000 行）
            if (sqlDialect.MaxRowsPerInsertValues < maxRowsPerBatch)
                maxRowsPerBatch = sqlDialect.MaxRowsPerInsertValues;

            return Math.Max(1, maxRowsPerBatch);
        }
    }
}
