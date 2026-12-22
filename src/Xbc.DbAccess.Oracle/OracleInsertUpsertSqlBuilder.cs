using System.Text;

namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle INSERT/Upsert 语句组装方言。
    /// </summary>
    internal sealed class OracleInsertUpsertSqlBuilder : InsertUpsertSqlBuilderBase
    {
        public static readonly OracleInsertUpsertSqlBuilder Instance = new OracleInsertUpsertSqlBuilder();

        private OracleInsertUpsertSqlBuilder()
        {
        }

        /// <inheritdoc />
        /// <remarks>生成 RETURNING INTO 子句，自增 ID 由提供程序在执行后写回输出参数，不产生结果集。</remarks>
        protected override string BuildInsertOutputClauseAfterValues(string identityColumn, string identityParameterName)
        {
            return $"RETURNING {identityColumn} INTO {identityParameterName}";
        }

        /// <inheritdoc />
        /// <remarks>MERGE 主键匹配时更新、不匹配时插入（要求 Oracle 9i+）；MERGE 不支持 RETURNING INTO，语句不生成自增 ID 取回子句，identityColumn 被忽略。</remarks>
        protected override string BuildUpsertSqlCore(
            string tableName,
            List<string> insertColumns,
            List<string> insertValues,
            string conflictKey,
            List<string> updateColumns,
            string identityColumn = null)
        {
            // 更新赋值清单：目标列 = 源表列
            var updateAssignments = new List<string>(updateColumns.Count);
            foreach (var column in updateColumns)
            {
                updateAssignments.Add($"t.{column} = src.{column}");
            }

            // 源表列清单：插入列用对应参数占位符；冲突键被排除（自增主键）时以 NULL 填充，ON 永不匹配、恒走插入路径
            var sourceColumns = new List<string>(insertColumns.Count + 1);
            for (int i = 0; i < insertColumns.Count; i++)
            {
                sourceColumns.Add($"{insertValues[i]} AS {insertColumns[i]}");
            }

            if (!insertColumns.Contains(conflictKey))
                sourceColumns.Add($"NULL AS {conflictKey}");

            var sourceValueColumns = new List<string>(insertColumns.Count);
            foreach (var column in insertColumns)
            {
                sourceValueColumns.Add($"src.{column}");
            }

            var sqlBuilder = new StringBuilder();
            sqlBuilder.AppendLine($"MERGE INTO {tableName} t");
            sqlBuilder.AppendLine($"USING (SELECT {string.Join(", ", sourceColumns)} FROM DUAL) src");
            sqlBuilder.AppendLine($"ON (t.{conflictKey} = src.{conflictKey})");
            sqlBuilder.AppendLine("WHEN MATCHED THEN");
            sqlBuilder.AppendLine($"    UPDATE SET {string.Join(", ", updateAssignments)}");

            sqlBuilder.AppendLine("WHEN NOT MATCHED THEN");
            // MERGE 的 INSERT 子句不带 INTO（区别于普通 INSERT INTO）
            sqlBuilder.AppendLine($"    INSERT ({string.Join(", ", insertColumns)})");
            sqlBuilder.AppendLine($"    VALUES ({string.Join(", ", sourceValueColumns)})");
            return sqlBuilder.ToString();
        }
    }
}
