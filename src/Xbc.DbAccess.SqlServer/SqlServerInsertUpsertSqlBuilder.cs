using System.Text;

namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server INSERT/Upsert 语句组装方言（无状态单例，经 <see cref="SqlServerSqlBuilder.InsertUpsert"/> 挂载）。
    /// </summary>
    internal sealed class SqlServerInsertUpsertSqlBuilder : InsertUpsertSqlBuilderBase
    {
        /// <summary>
        /// SQL Server INSERT/Upsert 语句组装方言实例。
        /// </summary>
        public static readonly SqlServerInsertUpsertSqlBuilder Instance = new SqlServerInsertUpsertSqlBuilder();

        private SqlServerInsertUpsertSqlBuilder()
        {
        }

        /// <summary>
        /// 构建位于列清单与 VALUES 之间的自增 ID 输出子句：OUTPUT INSERTED，以结果集方式返回（由调用方以 ExecuteScalar 读取）。
        /// </summary>
        /// <param name="identityColumn">自增列名。</param>
        protected override string BuildInsertOutputClauseBeforeValues(string identityColumn)
        {
            // 已知限制：目标表存在启用的触发器时，不带 INTO 的 OUTPUT 子句会被 SQL Server 拒绝执行，
            // 此类表需移除触发器或在实体映射上改用数据库端默认值方案
            return $"OUTPUT INSERTED.{identityColumn}";
        }

        /// <summary>
        /// 构建 Upsert 语句：MERGE 主键匹配时更新，不匹配时插入（要求 SQL Server 2008+）。
        /// <para>已知限制：目标表存在启用的触发器时，OUTPUT 子句会被 SQL Server 拒绝执行（与 INSERT 的 OUTPUT 一致）。</para>
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="insertColumns">插入列名列表（含主键；自增列为默认值时排除、带显式值时包含）。</param>
        /// <param name="insertValues">插入值列表（参数占位符，与 insertColumns 平行）。</param>
        /// <param name="conflictKey">冲突键列名（主键列名）。</param>
        /// <param name="updateColumns">更新列名列表（由入口统一推导传入）。</param>
        /// <param name="identityColumn">自增列名，null 表示无自增列参与取回。</param>
        protected override string BuildUpsertSqlCore(string tableName, List<string> insertColumns, List<string> insertValues, string conflictKey, List<string> updateColumns, string identityColumn = null)
        {
            // 更新赋值清单：目标列 = 源表列，string.Join 单行拼接（与 EntitySet 的 SET 风格一致）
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

            // INSERT 子句的值清单引用源表列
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

            // 自增 ID 取回：OUTPUT INSERTED 以结果集方式返回
            if (identityColumn != null)
                sqlBuilder.AppendLine($"OUTPUT INSERTED.{identityColumn};");
            else
                sqlBuilder.AppendLine(";");// MERGE 语句必须以分号结尾

            return sqlBuilder.ToString();
        }
    }
}
