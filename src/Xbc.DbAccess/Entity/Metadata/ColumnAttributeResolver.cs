using System.Data;
using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 列特性解析器，将实体属性的特性标注与主键命名约定装配为列元数据。
    /// </summary>
    internal static class ColumnAttributeResolver
    {
        /// <summary>
        /// 解析属性的特性标注与主键命名约定，装配属性对应的列元数据。
        /// </summary>
        /// <param name="entityType">实体类型，用于异常消息与主键命名约定。</param>
        /// <param name="entityInstance">实体实例，用于读取属性初始值快照。</param>
        /// <param name="property">待装配的属性。</param>
        /// <returns>列元数据，属性标记 [NotMapped] 或不可映射时为 null。</returns>
        internal static ColumnMetadata Resolve(Type entityType, object entityInstance, PropertyInfo property)
        {
            // 一次性获取属性级映射特性，互斥校验与后续分派共用
            var pkAttr = property.GetCustomAttribute<PrimaryKeyAttribute>();
            var columnAttr = property.GetCustomAttribute<ColumnAttribute>();
            var navigationAttr = property.GetCustomAttribute<NavigationAttribute>();
            var notMappedAttr = property.GetCustomAttribute<NotMappedAttribute>();
            var propertyNameDisplay = $"{entityType}.{property.Name}";// 属性显示名，用于冲突类异常消息

            // 属性级映射特性互斥校验（先于所有构建路径）
            ValidateAttributeExclusivity(pkAttr, columnAttr, navigationAttr, notMappedAttr, propertyNameDisplay);

            // [NotMapped] 表示不参与映射（列与导航），优先于命名约定，允许忽略符合主键命名规则的属性
            if (notMappedAttr != null)
                return null;

            // 判断是否为主键
            var isPrimaryKey = pkAttr != null || IsPrimaryKeyName(entityType, property.Name);
            if (isPrimaryKey)
            {
                // 拦截约定主键 + [Column]/[Navigation] 的组合
                if (columnAttr != null || navigationAttr != null)
                    throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 符合主键命名约定，不能标记 [Column] 或 [Navigation]。");

                return ColumnMetadataBuilder.Build(entityType, entityInstance, new ColumnMetadataConfig
                {
                    Source = ColumnMetadataConfigSource.Explicit,
                    PropertyInfo = property,
                    ColumnName = pkAttr?.Name ?? property.Name,
                    IsPrimaryKey = true,
                    IsIdentity = pkAttr?.IsIdentity ?? false,
                    DbNullHandling = DbNullHandling.Default,
                    DbType = pkAttr != null ? NormalizeDbType(pkAttr.DbType) : null,
                });
            }

            // 非主键列：标记 [Column] 为显式声明，未标记为约定候选（无映射手段时由 Build 静默跳过）
            return ColumnMetadataBuilder.Build(entityType, entityInstance, new ColumnMetadataConfig
            {
                Source = columnAttr != null ? ColumnMetadataConfigSource.Explicit : ColumnMetadataConfigSource.Implicit,
                PropertyInfo = property,
                ColumnName = columnAttr?.Name ?? property.Name,
                IsPrimaryKey = false,
                IsIdentity = columnAttr?.IsIdentity ?? false,
                IsConcurrencyToken = columnAttr?.IsConcurrencyToken ?? false,
                DbNullHandling = columnAttr?.DbNullHandling ?? DbNullHandling.Default,
                DbType = columnAttr != null ? NormalizeDbType(columnAttr.DbType) : null,
                ConverterType = columnAttr?.ConverterType,
                EnumAsString = columnAttr?.EnumAsString ?? false,
                IsJson = columnAttr?.IsJson ?? false,
            });
        }

        /// <summary>
        /// 校验属性级映射特性（[PrimaryKey]/[Column]/[Navigation]/[NotMapped]）至多声明一个。
        /// </summary>
        private static void ValidateAttributeExclusivity(
            PrimaryKeyAttribute pkAttr,
            ColumnAttribute columnAttr,
            NavigationAttribute navigationAttr,
            NotMappedAttribute notMappedAttr,
            string propertyNameDisplay)
        {
            var declared = new List<string>(4);
            if (pkAttr != null)
                declared.Add("[PrimaryKey]");

            if (columnAttr != null)
                declared.Add("[Column]");

            if (navigationAttr != null)
                declared.Add("[Navigation]");

            if (notMappedAttr != null)
                declared.Add("[NotMapped]");

            if (declared.Count > 1)
                throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 同时声明了 {string.Join("、", declared)}，至多声明一个。");
        }

        /// <summary>
        /// 检查属性名是否符合主键命名约定（属性名为 "Id" 或 "{TypeName}Id"，不区分大小写）。
        /// </summary>
        private static bool IsPrimaryKeyName(Type entityType, string propertyName)
        {
            return propertyName.Equals("Id", StringComparison.OrdinalIgnoreCase) ||
                   propertyName.Equals($"{entityType.Name}Id", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 将特性声明的 DbType 取值归一为可空形式（null 表示未指定，按属性类型推断）。
        /// </summary>
        private static DbType? NormalizeDbType(object dbType)
        {
            if (dbType == null)
                return null;

            // object 侧无编译期约束，非 DbType 取值构建期报出
            if (dbType is not DbType value)
                throw new InvalidOperationException($"DbType 配置的值 '{dbType}' 不是有效的 {typeof(DbType)} 枚举值。");

            return value;
        }
    }
}
