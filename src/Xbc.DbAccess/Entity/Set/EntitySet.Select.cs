using System.Data.Common;
using System.Linq.Expressions;

namespace Xbc.DbAccess.Entity
{
    /// <content>
    /// 查询操作及主键查询 SQL 构建（按主键查找与按谓词查询，导航属性经 Where 组合查询侧的 Include/ThenInclude 加载）。
    /// </content>
    internal sealed partial class EntitySet<T>
    {
        /// <inheritdoc/>
        public Task<T> FindAsync(object key, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(key, nameof(key));
            ThrowIfNoPrimaryKey();

            // 结构化单表起源：主键等值片段存入 TableRef，终结组装时按终结形态物化为 SELECT
            var tableRef = BuildFindByPrimaryKeyTableRef(key);
            return new EntityQuery<T>(dbAccess, null, null, tableRef: tableRef).SingleOrDefaultAsync(cancellationToken);
        }

        /// <inheritdoc/>
        public IEntityQuery<T> Where(Expression<Func<T, bool>> predicate)
        {
            Guard.ThrowIfNull(predicate, nameof(predicate));

            // 结构化单表起源：谓词片段与参数存入 TableRef；显式映射列清单（未映射列如审计列不进入框架 SQL）；
            // 谓词能力与条件 UPDATE/DELETE 一致，闭包变量一律参数化
            var translation = TranslatePredicate(predicate, new ParameterNameAllocator());
            var tableRef = new TableRef(quotedTableName, quotedColumnNames,
                new List<(string Fragment, DbParameter[] Parameters)> { (translation.WhereClause, translation.Parameters.ToArray()) });
            return new EntityQuery<T>(dbAccess, null, null, tableRef: tableRef);
        }

        /// <inheritdoc/>
        public IEntityQuery<T> AsQuery()
        {
            // 结构化单表起源：无过滤片段；列清单为显式映射列（替代 SELECT *，未映射列不进入框架 SQL）
            return new EntityQuery<T>(dbAccess, null, null,
                tableRef: new TableRef(quotedTableName, quotedColumnNames));
        }

        /// <summary>
        /// 构建根据主键查询实体的结构化单表起源：主键等值片段与参数存入 TableRef（显式映射列清单，未映射列不进入框架 SQL），
        /// 终结组装时物化为 SELECT。
        /// </summary>
        /// <param name="pkValue">主键值。</param>
        private TableRef BuildFindByPrimaryKeyTableRef(object pkValue)
        {
            var pk = entityMetadata.PrimaryKey;
            pkValue = ValidatePrimaryKeyValue(pkValue, pk);

            // 主键参数与其他语句构建统一走分配器分配（分配器内部统一清理与防重名）：
            // 单参数当前无重名冲突，但统一调用形式后语句参数演化时防重名契约天然成立，不依赖单参数注释约定
            var allocator = new ParameterNameAllocator();
            var pkParameter = pk.CreateParameterForProperty(parameterBuilder, allocator, pkValue);
            var pkEqualsClause = $"{sqlDialect.QuoteIdentifier(pk.ColumnName)} = {pkParameter.ParameterName}";

            return new TableRef(quotedTableName, quotedColumnNames,
                new List<(string Fragment, DbParameter[] Parameters)> { (pkEqualsClause, new[] { pkParameter }) });
        }

        /// <summary>
        /// 校验主键值类型与主键属性类型兼容：类型匹配直接返回；数值主键接受可转换值（如传 long 而主键为 int）；否则抛 <see cref="ArgumentException"/>。
        /// </summary>
        /// <param name="pkValue">调用方传入的主键值，不能为 null。</param>
        /// <param name="pk">主键列元数据。</param>
        /// <returns>与主键属性类型兼容的主键值。</returns>
        private static object ValidatePrimaryKeyValue(object pkValue, ColumnMetadata pk)
        {
            var pkType = pk.PropertyType;
            if (pkType.IsInstanceOfType(pkValue))
                return pkValue;

            // 主键类型全集限定见 ColumnMetadataBuilder.IsValidPrimaryKeyType（int/uint/long/ulong/string/Guid），仅数值主键接受可转换值
            Exception convertError = null;
            if (IsNumericPrimaryKeyType(pkType) && pkValue is IConvertible)
            {
                try
                {
                    return Convert.ChangeType(pkValue, pkType);
                }
                catch (Exception ex) when (ex is FormatException || ex is OverflowException || ex is InvalidCastException)
                {
                    // 保留原始异常细节，避免诊断信息丢失根因
                    convertError = ex;
                }
            }

            throw new ArgumentException($"主键值类型 '{pkValue.GetType()}' 与实体 '{typeof(T)}' 的主键类型 '{pkType}' 不兼容。", "key", convertError);
        }

        /// <summary>
        /// 检查类型是否为数值主键类型（32/64 位整数）。
        /// <para>数值主键在按主键查找时接受可转换的值（传入类型可与主键类型不同），string/Guid 主键要求严格类型匹配。</para>
        /// </summary>
        private static bool IsNumericPrimaryKeyType(Type type)
        {
            return type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong);
        }
    }
}
