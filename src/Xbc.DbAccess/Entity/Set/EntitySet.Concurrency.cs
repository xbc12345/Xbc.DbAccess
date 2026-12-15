using System.Data.Common;

namespace Xbc.DbAccess.Entity
{
    /// <content>
    /// 乐观并发令牌的生成与校验辅助（令牌列经 <c>[Column(IsConcurrencyToken = true)]</c> 声明）。
    /// <para>插入时生成初始令牌；实体版更新/删除校验令牌，0 行命中时抛 <see cref="DbConcurrencyException"/>，
    /// 更新成功后换发回填新令牌，删除无换发；条件更新/删除与 Upsert 不校验令牌。</para>
    /// </content>
    internal sealed partial class EntitySet<T>
    {
        /// <summary>
        /// 确保实体持有初始并发令牌，未配置令牌列时直接返回，值为 null 或空数组时生成初始 Guid 字节并写入实体，已有值时不动（调用方显式设置的令牌被尊重）。
        /// <para>供纯插入路径在构建 SQL 前调用；更新类路径的令牌作为版本号须前进，直接生成新值（<see cref="GenerateConcurrencyToken"/>），不经本方法。</para>
        /// </summary>
        private void EnsureConcurrencyToken(T entity)
        {
            var tokenColumn = entityMetadata.ConcurrencyTokenColumn;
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
        /// 读取实体的当前并发令牌用于 WHERE 等值条件，调用方须已确认实体配置了令牌列。
        /// </summary>
        private byte[] GetRequiredConcurrencyToken(T entity)
        {
            var tokenColumn = entityMetadata.ConcurrencyTokenColumn;
            var token = tokenColumn.GetValue(entity) as byte[];

            if (token == null || token.Length == 0)
                throw new InvalidOperationException(
                    $"实体表 '{entityMetadata.TableName}' 的并发令牌列 '{tokenColumn.ColumnName}' 值为空，" +
                    "无法执行乐观并发校验，请通过完整查询加载实体或先设置令牌值。");

            return token;
        }

        /// <summary>
        /// 实体版更新/删除影响行数为 0 时判定并发冲突，配置令牌列时抛出 <see cref="DbConcurrencyException"/>。
        /// </summary>
        private void ThrowIfConcurrencyConflict(int affectedRows)
        {
            if (affectedRows != 0 || entityMetadata.ConcurrencyTokenColumn == null)
                return;

            throw new DbConcurrencyException($"表 '{entityMetadata.TableName}' 的乐观并发校验失败，影响行数为 0，目标行不存在或并发令牌已被其他操作修改，两种原因不可区分，请重新查询实体后重试。");
        }

        /// <summary>
        /// 构建并发令牌列的 SET 子句项（UPDATE 路径换发新令牌，如 <c>[RowVersion] = @RowVersion</c>），新令牌在方法内生成，
        /// 参数名经 allocator 分配，与同语句其他参数互不冲突。调用方须已确认实体配置了令牌列。
        /// </summary>
        /// <param name="allocator">参数名分配器。</param>
        /// <param name="newTokenParameter">新令牌参数（已写入生成值），由调用方追加进参数组。</param>
        private string BuildConcurrencyTokenSetClause(ParameterNameAllocator allocator, out DbParameter newTokenParameter)
        {
            var tokenColumn = entityMetadata.ConcurrencyTokenColumn;
            var newToken = GenerateConcurrencyToken();
            newTokenParameter = tokenColumn.CreateParameterForDbValue(parameterBuilder, allocator, newToken);
            return $"{sqlDialect.QuoteIdentifier(tokenColumn.ColumnName)} = {newTokenParameter.ParameterName}";
        }

        /// <summary>
        /// 构建并发令牌列的 WHERE 等值条件（更新/删除路径，如 <c>[RowVersion] = @RowVersion_Old</c>），与旧令牌等值做乐观并发校验，
        /// 旧令牌由方法内从实体读取（空令牌抛 <see cref="InvalidOperationException"/>），参数名以 <c>_Old</c> 后缀与 SET 侧新值区分，
        /// 与其他参数名冲突时由分配器自动让位。调用方须已确认实体配置了令牌列。
        /// </summary>
        /// <param name="entity">实体（读取当前令牌）。</param>
        /// <param name="allocator">参数名分配器。</param>
        /// <param name="oldTokenParameter">旧令牌等值参数，由调用方追加进参数组。</param>
        private string BuildConcurrencyTokenCondition(T entity, ParameterNameAllocator allocator, out DbParameter oldTokenParameter)
        {
            var tokenColumn = entityMetadata.ConcurrencyTokenColumn;
            var oldToken = GetRequiredConcurrencyToken(entity);
            oldTokenParameter = tokenColumn.CreateParameterForDbValue(
                parameterBuilder,
                allocator.Allocate(tokenColumn.ColumnName + "_Old"),
                oldToken);
            return $"{sqlDialect.QuoteIdentifier(tokenColumn.ColumnName)} = {oldTokenParameter.ParameterName}";
        }
    }
}
