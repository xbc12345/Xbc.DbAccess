using System.Text;

namespace Xbc.DbAccess.MySql
{
    /// <summary>
    /// MySQL INSERT/Upsert 语句组装方言。
    /// </summary>
    internal sealed class MySqlInsertUpsertSqlBuilder : InsertUpsertSqlBuilderBase
    {
        public static readonly MySqlInsertUpsertSqlBuilder Instance = new MySqlInsertUpsertSqlBuilder();

        private MySqlInsertUpsertSqlBuilder()
        {
        }

        /// <inheritdoc />
        /// <remarks>任意唯一键冲突即触发更新，受影响行数按 MySQL 语义返回 2；语句不生成自增 ID 取回子句，identityColumn 被忽略。</remarks>
        protected override string BuildUpsertSqlCore(
            string tableName,
            List<string> insertColumns,
            List<string> insertValues,
            string conflictKey,
            List<string> updateColumns,
            string identityColumn = null)
        {
            // 更新赋值清单：列 = VALUES(列)
            var assignments = new List<string>(updateColumns.Count);
            foreach (var column in updateColumns)
            {
                assignments.Add($"{column} = VALUES({column})");
            }

            var sqlBuilder = new StringBuilder();
            sqlBuilder.AppendLine($"INSERT INTO {tableName}");
            sqlBuilder.AppendLine($"    ({string.Join(", ", insertColumns)})");
            sqlBuilder.AppendLine("VALUES");
            sqlBuilder.AppendLine($"    ({string.Join(", ", insertValues)})");
            sqlBuilder.AppendLine($"ON DUPLICATE KEY UPDATE {string.Join(", ", assignments)}");
            return sqlBuilder.ToString();
        }
    }
}
