using System.Text;

namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL INSERT/Upsert 语句组装方言。
    /// </summary>
    internal sealed class NpgsqlInsertUpsertSqlBuilder : InsertUpsertSqlBuilderBase
    {
        public static readonly NpgsqlInsertUpsertSqlBuilder Instance = new NpgsqlInsertUpsertSqlBuilder();

        private NpgsqlInsertUpsertSqlBuilder()
        {
        }

        /// <inheritdoc />
        /// <remarks>生成 RETURNING 自增列子句，以结果集方式返回，位于语句尾部。</remarks>
        protected override string BuildInsertOutputClauseAfterValues(string identityColumn, string identityParameterName)
        {
            return $"RETURNING {identityColumn}";
        }

        /// <inheritdoc />
        /// <remarks>仅主键冲突触发更新，其他唯一约束冲突直接抛出约束异常（要求 PostgreSQL 9.5+）；自增 ID 以 RETURNING 子句在语句尾部取回。</remarks>
        protected override string BuildUpsertSqlCore(
            string tableName,
            List<string> insertColumns,
            List<string> insertValues,
            string conflictKey,
            List<string> updateColumns,
            string identityColumn = null)
        {
            // 更新赋值清单：列 = EXCLUDED.列
            var updateAssignments = new List<string>(updateColumns.Count);
            foreach (var column in updateColumns)
            {
                updateAssignments.Add($"{column} = EXCLUDED.{column}");
            }

            var sqlBuilder = new StringBuilder();
            sqlBuilder.AppendLine($"INSERT INTO {tableName}");
            sqlBuilder.AppendLine($"    ({string.Join(", ", insertColumns)})");
            sqlBuilder.AppendLine("VALUES");
            sqlBuilder.AppendLine($"    ({string.Join(", ", insertValues)})");
            sqlBuilder.AppendLine($"ON CONFLICT ({conflictKey}) DO UPDATE SET {string.Join(", ", updateAssignments)}");

            if (identityColumn != null)
                sqlBuilder.AppendLine($"RETURNING {identityColumn}");

            return sqlBuilder.ToString();
        }
    }
}
