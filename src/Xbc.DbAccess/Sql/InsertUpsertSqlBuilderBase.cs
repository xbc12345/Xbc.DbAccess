using System.Text;

namespace Xbc.DbAccess
{
    /// <summary>
    /// INSERT/Upsert 语句组装基类（组装子协议，经 <see cref="ISqlBuilder.InsertUpsert"/> 挂载，独立无状态单例）。
    /// <para>组装链零方言依赖：列名与值均由调用方预引用/参数化后传入，本链只做拼接，引用语义由持有方言的调用方（如 <c>EntitySet</c>）承担。</para>
    /// </summary>
    internal abstract class InsertUpsertSqlBuilderBase : IInsertUpsertSqlBuilder
    {
        /// <inheritdoc />
        /// <remarks>基类负责参数校验与 INSERT 主体拼接，自增 ID 输出子句由派生类按位置重写
        /// （<see cref="BuildInsertOutputClauseBeforeValues"/> 或 <see cref="BuildInsertOutputClauseAfterValues"/>）。</remarks>
        public virtual string BuildInsertSql(string tableName, List<string> columns, List<string> values, string identityColumn = null, string identityParameterName = null)
        {
            Guard.ThrowIfNullOrWhiteSpace(tableName, nameof(tableName));
            Guard.ThrowIfNullOrEmpty(columns, nameof(columns));
            Guard.ThrowIfNullOrEmpty(values, nameof(values));

            if (values.Count != columns.Count)
                throw new ArgumentException("参数 values 的长度与 columns 的长度不匹配。", nameof(values));

            // 自增列名非 null 时探询输出子句
            string outputClause = null;
            bool placeBeforeValues = false;
            if (identityColumn != null)
                outputClause = ResolveInsertOutputClause(identityColumn, identityParameterName, out placeBeforeValues);

            var sqlBuilder = new StringBuilder();
            sqlBuilder.AppendLine($"INSERT INTO {tableName}");
            sqlBuilder.AppendLine($"    ({string.Join(", ", columns)})");

            if (placeBeforeValues)
                sqlBuilder.AppendLine(outputClause);

            sqlBuilder.AppendLine("VALUES");
            sqlBuilder.AppendLine($"    ({string.Join(", ", values)})");

            if (outputClause != null && !placeBeforeValues)
                sqlBuilder.AppendLine(outputClause);

            return sqlBuilder.ToString();
        }

        /// <summary>
        /// 决定自增取回子句放在哪：先看方言是否实现"列清单与 VALUES 之间"（SQL Server 的 OUTPUT），
        /// 没有再看语句尾部（RETURNING/RETURNING INTO）。
        /// </summary>
        /// <param name="identityColumn">自增列名。</param>
        /// <param name="identityParameterName">自增 ID 输出参数名（含前缀）。</param>
        /// <param name="placeBeforeValues">输出子句是否位于列清单与 VALUES 之间。</param>
        /// <returns>输出子句 SQL（不含行尾换行），方言两个位置钩子均未实现时抛出 <see cref="NotSupportedException"/>。</returns>
        private string ResolveInsertOutputClause(string identityColumn, string identityParameterName, out bool placeBeforeValues)
        {
            var clause = BuildInsertOutputClauseBeforeValues(identityColumn);
            if (clause != null)
            {
                placeBeforeValues = true;
                return clause;
            }

            placeBeforeValues = false;
            return BuildInsertOutputClauseAfterValues(identityColumn, identityParameterName);
        }

        /// <summary>
        /// 构建位于列清单与 VALUES 之间的自增 ID 输出子句（SQL Server 的 <c>OUTPUT INSERTED.列名</c>）。
        /// <para>默认返回 null 表示方言的输出子句不在此位置，基类转而调用 <see cref="BuildInsertOutputClauseAfterValues"/>。</para>
        /// </summary>
        /// <param name="identityColumn">自增列名。</param>
        /// <returns>输出子句 SQL（不含前后空白），不在此位置时返回 null。</returns>
        protected virtual string BuildInsertOutputClauseBeforeValues(string identityColumn) => null;

        /// <summary>
        /// 构建位于语句尾部的自增 ID 输出子句（RETURNING/RETURNING INTO），由支持对应取回方式的方言重写
        /// （与 <see cref="IInsertIdentityDialect.GetInsertIdentityMode"/> 的判定一一对应）。
        /// <para>默认抛出 <see cref="NotSupportedException"/>。</para>
        /// </summary>
        /// <param name="identityColumn">自增列名。</param>
        /// <param name="identityParameterName">自增 ID 输出参数名（含前缀）。</param>
        protected virtual string BuildInsertOutputClauseAfterValues(string identityColumn, string identityParameterName)
        {
            throw new NotSupportedException(
                $"SQL 构建器 '{GetType()}' 未实现 INSERT 语句的自增 ID 输出子句（OUTPUT/RETURNING/RETURNING INTO），" +
                $"请重写 {nameof(BuildInsertOutputClauseBeforeValues)} 或 {nameof(BuildInsertOutputClauseAfterValues)}，" +
                $"或检查自增取回方言的 {nameof(IInsertIdentityDialect.GetInsertIdentityMode)} 配置。");
        }

        /// <inheritdoc />
        public string BuildUpsertSql(string tableName, List<string> columns, List<string> values, string conflictKey, string identityColumn = null)
        {
            Guard.ThrowIfNullOrWhiteSpace(tableName, nameof(tableName));
            Guard.ThrowIfNullOrEmpty(columns, nameof(columns));
            Guard.ThrowIfNullOrEmpty(values, nameof(values));
            Guard.ThrowIfNullOrWhiteSpace(conflictKey, nameof(conflictKey));

            if (values.Count != columns.Count)
                throw new ArgumentException("参数 values 的长度与 columns 的长度不匹配。", nameof(values));

            // 更新列 = 插入列减冲突键（显式写入的自增列不再自动排除，MERGE 类方言不允许更新自增列时由数据库拒绝）
            var updateColumns = new List<string>(columns.Count);
            foreach (var column in columns)
            {
                if (column != conflictKey)
                    updateColumns.Add(column);
            }

            if (updateColumns.Count == 0)
                throw new ArgumentException("除冲突键外没有可更新的列，无法构建 Upsert 语句。", nameof(columns));

            return BuildUpsertSqlCore(tableName, columns, values, conflictKey, updateColumns, identityColumn);
        }

        /// <summary>
        /// 构建 Upsert 语句的方言特定 SQL（ON CONFLICT/ON DUPLICATE KEY UPDATE/MERGE），由支持 Upsert 的方言重写。
        /// <para>默认抛出 <see cref="NotSupportedException"/>。</para>
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="insertColumns">列名列表（含主键；自增列默认值时排除，显式值时包含）。</param>
        /// <param name="insertValues">值占位符列表（与列名列表平行）。</param>
        /// <param name="conflictKey">冲突键列名（主键列名）。</param>
        /// <param name="updateColumns">更新列名列表（由入口统一推导传入）。</param>
        /// <param name="identityColumn">自增列名，null 表示无自增列参与取回。</param>
        protected virtual string BuildUpsertSqlCore(string tableName, List<string> insertColumns, List<string> insertValues, string conflictKey, List<string> updateColumns, string identityColumn = null)
        {
            throw new NotSupportedException($"SQL 构建器 '{GetType()}' 未实现 Upsert 语句的构建，请重写 {nameof(BuildUpsertSqlCore)}。");
        }
    }
}
