using System.Text;

namespace Xbc.DbAccess.MySql
{
    /// <summary>
    /// MySQL INSERT/Upsert 语句组装方言（无状态单例，经 <see cref="MySqlSqlBuilder.InsertUpsert"/> 挂载）。
    /// </summary>
    internal sealed class MySqlInsertUpsertSqlBuilder : InsertUpsertSqlBuilderBase
    {
        /// <summary>
        /// MySQL INSERT/Upsert 语句组装方言实例。
        /// </summary>
        public static readonly MySqlInsertUpsertSqlBuilder Instance = new MySqlInsertUpsertSqlBuilder();

        /// <summary>
        ///
        /// </summary>
        private MySqlInsertUpsertSqlBuilder()
        {
        }

        /// <summary>
        /// 构建 Upsert 语句：ON DUPLICATE KEY UPDATE，键冲突时更新，不存在则插入。
        /// <para>MySQL 的冲突判定覆盖所有唯一键（不只主键），任何唯一键冲突都会触发更新路径；更新路径的受影响行数按 MySQL 语义返回 2。</para>
        /// <para>自增主键为默认值的 Upsert 由调用方直接走插入路径取回（不构造取回上下文），本方言不生成取回子句。</para>
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="insertColumns">插入列名列表（已引用，含主键；自增列为默认值时排除、带显式值时包含）。</param>
        /// <param name="insertValues">插入值列表（参数占位符，与 insertColumns 平行）。</param>
        /// <param name="conflictKey">冲突键列名（已引用，主键列名）。</param>
        /// <param name="updateColumns">更新列名列表（已引用，由入口统一推导传入）。</param>
        /// <param name="identity">自增列参与方式上下文，本方言不生成取回子句；显式写入形态直接按列清单写入（MySQL 允许显式插入自增列值）。</param>
        /// <returns></returns>
        protected override string BuildUpsertSqlCore(string tableName, List<string> insertColumns, List<string> insertValues, string conflictKey, List<string> updateColumns, InsertIdentityContext identity = null)
        {
            // 更新赋值清单：列 = VALUES(列)，string.Join 单行拼接（与 EntitySet 的 SET 风格一致）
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
