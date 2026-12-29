using System.Text;

namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server INSERT/Upsert 语句组装方言。
    /// </summary>
    internal sealed class SqlServerInsertUpsertSqlBuilder : InsertUpsertSqlBuilderBase
    {
        public static readonly SqlServerInsertUpsertSqlBuilder Instance = new SqlServerInsertUpsertSqlBuilder();

        private SqlServerInsertUpsertSqlBuilder()
        {
        }

        /// <inheritdoc />
        /// <remarks>生成 OUTPUT INSERTED 子句，位于列清单与 VALUES 之间，以结果集方式返回；目标表存在启用的 DML 触发器时被 SQL Server 拒绝执行。</remarks>
        protected override string BuildInsertOutputClauseBeforeValues(string identityColumn)
        {
            return $"OUTPUT INSERTED.{identityColumn}";
        }

        /// <inheritdoc />
        /// <remarks>MERGE 主键匹配时更新、不匹配时插入（要求 SQL Server 2008+）；目标表存在启用的 DML 触发器时 OUTPUT 子句被拒绝执行（与 INSERT 路径一致）；自增 ID 以尾部 OUTPUT INSERTED 取回。</remarks>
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
            sqlBuilder.AppendLine($"MERGE INTO {tableName} WITH (HOLDLOCK) AS t");
            sqlBuilder.AppendLine($"USING (SELECT {string.Join(", ", sourceColumns)}) AS src");
            sqlBuilder.AppendLine($"    ON t.{conflictKey} = src.{conflictKey}");
            sqlBuilder.AppendLine("WHEN MATCHED THEN");
            sqlBuilder.AppendLine($"    UPDATE SET {string.Join(", ", updateAssignments)}");

            sqlBuilder.AppendLine("WHEN NOT MATCHED THEN");
            // MERGE 的 INSERT 子句不带 INTO（区别于普通 INSERT INTO）
            sqlBuilder.AppendLine($"    INSERT ({string.Join(", ", insertColumns)})");
            sqlBuilder.AppendLine($"    VALUES ({string.Join(", ", sourceValueColumns)})");

            if (identityColumn != null)
                sqlBuilder.AppendLine($"OUTPUT INSERTED.{identityColumn};");
            else
                sqlBuilder.AppendLine(";");// MERGE 语句必须以分号结尾

            return sqlBuilder.ToString();
        }
    }
}
