using System.Data;
using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 列特性解析器，解析实体属性的特性标注与主键命名约定并装配列元数据。
    /// </summary>
    internal static class ColumnAttributeResolver
    {
        /// <summary>
        /// 解析属性的特性标注与主键命名约定，装配属性对应的列元数据。
        /// </summary>
        /// <param name="entityType">实体类型，用于异常消息。</param>
        /// <param name="entityInstance">实体实例，用于读取属性初始值。</param>
        /// <param name="property">要构建列元数据的属性信息。</param>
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
                // 拦截约定主键 + [Column]/[Navigation] 的组合：放行 [Navigation] 会使同一属性
                // 同时进入列集合与导航集合，首次装配即抛转型异常
                if (columnAttr != null || navigationAttr != null)
                    throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 符合主键命名约定（被识别为主键），不能标记 [Column] 或 [Navigation]，主键列请使用 [PrimaryKey] 特性配置。");

                return ColumnMetadataBuilder.Build(entityType, new ColumnMetadataConfig
                {
                    Source = ColumnConfigSource.Explicit,
                    PropertyInfo = property,
                    ColumnName = pkAttr?.Name ?? property.Name,
                    IsPrimaryKey = true,
                    IsIdentity = pkAttr?.IsIdentity ?? false,
                    DbNullHandling = DbNullHandling.Default,
                    // 透传 [PrimaryKey(DbType = ...)]：主键列同样可在写路径指定参数的数据库类型（如 string 主键指定 AnsiString）
                    DbType = pkAttr != null ? NormalizeDbType(pkAttr.DbType) : null,
                }, entityInstance);
            }

            // 非主键列的来源随 [Column] 标注显式性落位：标注为显式声明、未标注为约定候选列（无映射手段时由 Build 静默跳过）。
            // [Column(DbType = ...)] 不做与属性类型的兼容性校验：各提供程序对 DbType 的宽容度差异大，
            // 不兼容的组合由提供程序在首次执行时报错，此处仅校验取值本身是 DbType 枚举
            return ColumnMetadataBuilder.Build(entityType, new ColumnMetadataConfig
            {
                Source = columnAttr != null ? ColumnConfigSource.Explicit : ColumnConfigSource.Implicit,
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
            }, entityInstance);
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
                throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 同时声明了 {string.Join("、", declared)}，属性级映射特性至多声明一个。");
        }

        /// <summary>
        /// 检查属性名是否符合主键命名约定（属性名为 "Id" 或 "{TypeName}Id"，不区分大小写）。
        /// </summary>
        /// <param name="entityType">实体类型，用于构造约定主键名。</param>
        /// <param name="propertyName">属性名。</param>
        private static bool IsPrimaryKeyName(Type entityType, string propertyName)
        {
            // 注意：嵌套类的 Name 仅返回自身类名（不含外层类前缀），如 Foo.Bar 的 Name 为 "Bar"，
            // 故 "{TypeName}Id" 约定按嵌套类自身的短名构造（如 "BarId"），与非嵌套类的行为保持一致
            return propertyName.Equals("Id", StringComparison.OrdinalIgnoreCase) ||
                   propertyName.Equals($"{entityType.Name}Id", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 将特性声明的数据库类型统一为 <see cref="DbType"/> 可空形式（null 表示未指定，按 .NET 类型推断）。
        /// <para>特性实参不支持可空枚举（CS0655），且 <see cref="DbType.AnsiString"/> 值为 0 无法作"未指定"哨兵，
        /// 故特性侧以 object 属性承载，此处校验取值合法性。</para>
        /// </summary>
        /// <param name="dbType">特性声明的数据库类型（null 或 <see cref="DbType"/> 枚举值）。</param>
        /// <returns>统一后的数据库类型，未指定时为 null。</returns>
        private static DbType? NormalizeDbType(object dbType)
        {
            // null（object 属性默认值）表示未指定，按 .NET 类型推断
            if (dbType == null)
                return null;

            // object 属性接受任意特性常量，非 DbType 取值（如误传字符串 "String"）构建期即报出
            if (dbType is not DbType value)
                throw new InvalidOperationException($"DbType 配置的值 '{dbType}' 不是有效的 System.Data.DbType 枚举值，请使用 DbType 枚举（如 DbType.String）。");

            return value;
        }
    }
}
