using System.Text;

namespace Xbc.DbAccess
{
    /// <summary>
    /// INSERT/Upsert 语句组装基类，列名与值由调用方预引用/参数化后传入，自增输出子句与 Upsert 语句由派生类重写。
    /// </summary>
    internal abstract class InsertUpsertSqlBuilderBase : IInsertUpsertSqlBuilder
    {
        /// <inheritdoc />
        public virtual string BuildInsertSql(
            string tableName,
            List<string> columns,
            List<string> values,
            string identityColumn = null,
            string identityParameterName = null)
        {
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
        /// 依序探询列清单与 VALUES 之间、语句尾部两个位置钩子，取自增输出子句 SQL。
        /// </summary>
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
        /// 构建位于列清单与 VALUES 之间的自增 ID 输出子句，默认返回 null 表示不在此位置。
        /// </summary>
        protected virtual string BuildInsertOutputClauseBeforeValues(string identityColumn) => null;

        /// <summary>
        /// 构建位于语句尾部的自增 ID 输出子句（RETURNING/RETURNING INTO）。
        /// </summary>
        protected virtual string BuildInsertOutputClauseAfterValues(string identityColumn, string identityParameterName)
        {
            throw new NotSupportedException($"SQL 构建器 '{GetType()}' 未实现 INSERT 语句的自增 ID 输出子句，请重写 {nameof(BuildInsertOutputClauseBeforeValues)} 或 {nameof(BuildInsertOutputClauseAfterValues)}。");
        }

        /// <inheritdoc />
        public string BuildUpsertSql(
            string tableName,
            List<string> columns,
            List<string> values,
            string conflictKey,
            string identityColumn = null)
        {
            // 更新列 = 插入列 - 冲突键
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
        /// 构建 Upsert 语句的方言特定 SQL。
        /// </summary>
        protected virtual string BuildUpsertSqlCore(
            string tableName,
            List<string> insertColumns,
            List<string> insertValues,
            string conflictKey,
            List<string> updateColumns,
            string identityColumn = null)
        {
            throw new NotSupportedException($"SQL 构建器 '{GetType()}' 未实现 Upsert 语句的构建，请重写 {nameof(BuildUpsertSqlCore)}。");
        }
    }
}
