using System.Data.Common;

namespace Xbc.DbAccess.Entity
{
    /// <content>
    /// EntitySet.Concurrency.cs 实现乐观并发令牌的生成与校验（令牌列经 <c>[Column(IsConcurrencyToken = true)]</c> 声明）。
    /// <para>插入（单条/批量）：生成初始令牌，实体已有值时不覆盖。</para>
    /// <para>更新/删除：WHERE 校验旧令牌，0 行命中时抛 <see cref="DbConcurrencyException"/>；更新成功后换发新令牌并回填实体，删除无换发。</para>
    /// <para>条件更新/删除：不校验旧令牌，条件更新换发新令牌进 SET（无实体引用不回填，旧令牌失效使旧版本持有者在后续操作中检出冲突），条件删除无换发。</para>
    /// <para>Upsert：不校验旧令牌，总是换发新令牌到实体（插入路径成为新行初始令牌，更新路径使旧令牌失效），失败恢复旧令牌。</para>
    /// </content>
    internal sealed partial class EntitySet<T>
    {
        /// <summary>
        /// 确保实体持有初始并发令牌，为 null 或空数组时生成初始 Guid 字节写入实体，已有值时不覆盖；未配置令牌列时直接返回。
        /// </summary>
        private void EnsureConcurrencyToken(T entity)
        {
            var tokenColumn = entityMetadata.ConcurrencyToken;
            if (tokenColumn == null)
                return;

            var token = tokenColumn.GetValue(entity) as byte[];
            if (token == null || token.Length == 0)
                tokenColumn.SetValue(entity, GenerateConcurrencyToken());
        }

        /// <summary>
        /// 生成新的并发令牌（16 字节 Guid 字节）。
        /// </summary>
        private static byte[] GenerateConcurrencyToken()
        {
            // 不依赖数据库专属特性（如 SQL Server rowversion），跨数据库行为一致
            return Guid.NewGuid().ToByteArray();
        }

        /// <summary>
        /// 读取实体当前的并发令牌用于 WHERE 等值条件，调用方须已确认实体配置了令牌列。
        /// </summary>
        private byte[] GetRequiredConcurrencyToken(T entity)
        {
            var tokenColumn = entityMetadata.ConcurrencyToken;
            var token = tokenColumn.GetValue(entity) as byte[];

            if (token == null || token.Length == 0)
                throw new InvalidOperationException("实体的并发令牌值为空，无法执行乐观并发校验，请通过查询加载实体（令牌随查询返回），或显式设置数据库当前行的令牌值。");

            return token;
        }

        /// <summary>
        /// 若配置了乐观并发令牌列，且实体更新/删除时受影响的行数为 0，则判定并发冲突并抛出 <see cref="DbConcurrencyException"/>。
        /// </summary>
        private void ThrowIfConcurrencyConflict(int affectedRows)
        {
            if (affectedRows != 0 || entityMetadata.ConcurrencyToken == null)
                return;

            throw new DbConcurrencyException("乐观并发校验失败，影响行数为 0，可能是目标行不存在或令牌已被其他操作修改（两种原因不可区分）。");
        }

        /// <summary>
        /// 构建并发令牌列的 SET 子句项（如 <c>[RowVersion] = @RowVersion</c>），新令牌在方法内生成，调用方须已确认实体配置了令牌列。
        /// </summary>
        private string BuildConcurrencyTokenSetClause(ParameterNameAllocator allocator, out DbParameter newTokenParameter)
        {
            var tokenColumn = entityMetadata.ConcurrencyToken;
            var newToken = GenerateConcurrencyToken();
            newTokenParameter = tokenColumn.CreateParameterForDbValue(parameterBuilder, allocator, newToken);
            return $"{sqlDialect.QuoteIdentifier(tokenColumn.ColumnName)} = {newTokenParameter.ParameterName}";
        }

        /// <summary>
        /// 构建并发令牌列的 WHERE 等值条件（如 <c>[RowVersion] = @RowVersion_Old</c>），参数名以 <c>_Old</c> 后缀与 SET 侧新值区分，调用方须已确认实体配置了令牌列。
        /// </summary>
        private string BuildConcurrencyTokenCondition(T entity, ParameterNameAllocator allocator, out DbParameter oldTokenParameter)
        {
            var tokenColumn = entityMetadata.ConcurrencyToken;
            var oldToken = GetRequiredConcurrencyToken(entity);
            oldTokenParameter = tokenColumn.CreateParameterForDbValue(
                parameterBuilder,
                allocator.Allocate(tokenColumn.ColumnName + "_Old"),
                oldToken);
            return $"{sqlDialect.QuoteIdentifier(tokenColumn.ColumnName)} = {oldTokenParameter.ParameterName}";
        }
    }
}
