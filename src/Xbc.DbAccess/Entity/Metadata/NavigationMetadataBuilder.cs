using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 导航元数据构建器，解析导航关系类型与两端键映射，装配导航属性对应的不可变元数据实例。
    /// </summary>
    internal static class NavigationMetadataBuilder
    {
        /// <summary>
        /// 解析导航属性的关系类型与两端键映射，装配不可变的导航元数据实例。
        /// </summary>
        /// <param name="entityMetadata">本方实体的元数据。</param>
        /// <param name="property">导航属性信息。</param>
        /// <param name="thisKey">声明的本方键属性名，为空时走约定推断。</param>
        /// <param name="otherKey">声明的对方键属性名，为空时走约定推断。</param>
        internal static NavigationMetadata Build(EntityMetadata entityMetadata, PropertyInfo property, string thisKey, string otherKey)
        {
            var entityType = entityMetadata.EntityType;
            var propertyNameDisplay = $"{entityType}.{property.Name}";

            // 解析导航关系类型与对方实体类型
            var (navigationType, targetType) = ResolveNavigationType(property, propertyNameDisplay);

            // 验证对方实体类型是否有效
            if (!EntityMetadataCache.IsValidEntityType(targetType))
                throw new InvalidOperationException($"导航属性 '{propertyNameDisplay}' 的对方类型 '{targetType}' 不是有效的实体类型。");

            // 递归获取对方实体元数据，自引用/循环引用时命中构建中登记表，返回列已就绪的半成品实例
            var targetMetadata = EntityMetadataCache.GetMetadata(targetType);

            // 1:N 集合两端键为本方主键/对方外键，1:1 引用为本方外键/对方主键；声明的键名直接查找，未声明的走约定推断
            var thisKeyColumn = string.IsNullOrEmpty(thisKey)
                ? InferThisKey(entityMetadata, property, navigationType, propertyNameDisplay)
                : FindThisKeyColumn(entityMetadata, thisKey, propertyNameDisplay);
            var otherKeyColumn = string.IsNullOrEmpty(otherKey)
                ? InferOtherKey(entityType, navigationType, targetMetadata, propertyNameDisplay)
                : FindOtherKeyColumn(targetMetadata, otherKey, propertyNameDisplay);

            // 校验两端键列（转换器禁用 + 类型匹配）
            ValidateNavigationKeys(thisKeyColumn, otherKeyColumn, propertyNameDisplay);

            // 构建不可变的导航元数据实例（全部依赖已备齐；TargetEntityMetadata 构建后可能被缓存层规范化重指）
            return new NavigationMetadata(property, navigationType, targetType, targetMetadata, thisKeyColumn, otherKeyColumn);
        }

        /// <summary>
        /// 解析导航属性关系类型，集合属性判定 1:N 并返回元素类型，否则判定 1:1 引用返回属性类型本身。
        /// </summary>
        /// <param name="property">导航属性。</param>
        /// <param name="propertyNameDisplay">导航属性显示名，用于异常消息。</param>
        private static (NavigationType NavigationType, Type TargetType) ResolveNavigationType(PropertyInfo property, string propertyNameDisplay)
        {
            var propertyType = property.PropertyType;
            if (propertyType != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(propertyType))
            {
                // 集合类型：必须是泛型集合，且能接受 List<T> 赋值
                if (!TypeHelper.IsGenericEnumerable(propertyType, out var elementType) ||
                    !propertyType.IsAssignableFrom(typeof(List<>).MakeGenericType(elementType)))
                {
                    throw new InvalidOperationException($"导航属性 '{propertyNameDisplay}' 的集合类型 '{propertyType}' 不受支持，请使用 List<T> 或可被 List<T> 赋值的泛型接口。");
                }

                return (NavigationType.OneToMany, elementType);
            }

            return (NavigationType.OneToOne, propertyType);
        }

        /// <summary>
        /// 推断本方的键属性（ThisKey），1:N 集合取本方主键，1:1 引用取本方名为 "{导航属性名}Id" 的外键。
        /// </summary>
        private static ColumnMetadata InferThisKey(EntityMetadata entityMetadata, PropertyInfo property, NavigationType navigationType, string propertyNameDisplay)
        {
            if (navigationType == NavigationType.OneToMany)
            {
                if (entityMetadata.PrimaryKey == null)
                    throw new InvalidOperationException(
                        $"导航属性 '{propertyNameDisplay}'（1:N 集合）约定以本方主键作为 ThisKey，但本方实体未定义主键，" +
                        $"请定义主键或用 [Navigation(ThisKey = \"...\")] 显式指定。");

                return entityMetadata.PrimaryKey;
            }
            else
            {
                var inferredThisKey = $"{property.Name}Id";
                var thisKeyColumn = entityMetadata.GetColumn(inferredThisKey);
                if (thisKeyColumn == null)
                {
                    throw new InvalidOperationException(
                        $"导航属性 '{propertyNameDisplay}'（1:1 引用）约定的 ThisKey '{inferredThisKey}' 在本方实体中未找到，" +
                        $"请使用 [Navigation(ThisKey = \"...\")] 显式指定。");
                }

                // 自引用场景下 "{导航属性名}Id" 恰为本方主键名而非外键，装配会以主键值匹配引用，构建期拦截
                if (thisKeyColumn.IsPrimaryKey)
                {
                    throw new InvalidOperationException(
                        $"导航属性 '{propertyNameDisplay}'（1:1 引用）约定的 ThisKey '{inferredThisKey}' 是本方主键，" +
                        $"若有意将主键用作关联键（共享主键模式），请使用 [Navigation(ThisKey = \"...\", OtherKey = \"...\")] 显式指定。");
                }

                return thisKeyColumn;
            }
        }

        /// <summary>
        /// 推断对方实体的键属性（OtherKey），1:N 集合取对方中名为 "{本方类型名}Id" 的外键，1:1 引用取对方主键。
        /// </summary>
        private static ColumnMetadata InferOtherKey(Type entityType, NavigationType navigationType, EntityMetadata targetMetadata, string propertyNameDisplay)
        {
            var targetType = targetMetadata.EntityType;
            if (navigationType == NavigationType.OneToMany)
            {
                var inferredForeignKey = $"{entityType.Name}Id";
                var foreignKeyColumn = targetMetadata.GetColumn(inferredForeignKey);
                if (foreignKeyColumn == null)
                {
                    throw new InvalidOperationException(
                       $"导航属性 '{propertyNameDisplay}'（1:N 集合）约定的 OtherKey '{inferredForeignKey}' 在对方实体 '{targetType}' 中未找到，" +
                       $"请使用 [Navigation(OtherKey = \"...\")] 显式指定。");
                }

                // 自引用场景下 "{本方类型名}Id" 恰为对方主键名而非外键，装配会把本方实体自身作为唯一匹配元素，构建期拦截
                if (foreignKeyColumn.IsPrimaryKey)
                {
                    throw new InvalidOperationException(
                        $"导航属性 '{propertyNameDisplay}'（1:N 集合）约定的 OtherKey '{inferredForeignKey}' 是对方主键，" +
                        $"若有意将主键用作关联键，请使用 [Navigation(OtherKey = \"...\")] 显式指定。");
                }

                return foreignKeyColumn;
            }
            else
            {
                if (targetMetadata.PrimaryKey == null)
                    throw new InvalidOperationException(
                        $"导航属性 '{propertyNameDisplay}'（1:1 引用）约定以对方主键作为 OtherKey，但对方实体 '{targetType}' 未定义主键，" +
                        $"请定义主键或用 [Navigation(OtherKey = \"...\")] 显式指定。");

                return targetMetadata.PrimaryKey;
            }
        }

        /// <summary>
        /// 在本方实体中查找 ThisKey 对应的列元数据。
        /// </summary>
        private static ColumnMetadata FindThisKeyColumn(EntityMetadata entityMetadata, string thisKey, string propertyNameDisplay)
        {
            var column = entityMetadata.GetColumn(thisKey);
            if (column == null)
                throw new InvalidOperationException(
                    $"导航属性 '{propertyNameDisplay}' 的 ThisKey '{thisKey}' 在本方实体中未找到，" +
                    $"请检查 [Navigation(ThisKey = ...)] 指定的属性名。");

            return column;
        }

        /// <summary>
        /// 在对方实体中查找 OtherKey 对应的列元数据。
        /// </summary>
        private static ColumnMetadata FindOtherKeyColumn(EntityMetadata targetMetadata, string otherKey, string propertyNameDisplay)
        {
            var column = targetMetadata.GetColumn(otherKey);
            if (column == null)
                throw new InvalidOperationException(
                    $"导航属性 '{propertyNameDisplay}' 的 OtherKey '{otherKey}' 在对方实体 '{targetMetadata.EntityType}' 中未找到，" +
                    $"请检查 [Navigation(OtherKey = ...)] 指定的属性名。");

            return column;
        }

        /// <summary>
        /// 校验两端键列禁配与类型一致性。
        /// </summary>
        private static void ValidateNavigationKeys(ColumnMetadata thisKeyColumn, ColumnMetadata otherKeyColumn, string propertyNameDisplay)
        {
            ThrowIfInvalidNavigationKey(thisKeyColumn, propertyNameDisplay, "ThisKey");
            ThrowIfInvalidNavigationKey(otherKeyColumn, propertyNameDisplay, "OtherKey");

            var thisKeyEffectiveType = Nullable.GetUnderlyingType(thisKeyColumn.PropertyType) ?? thisKeyColumn.PropertyType;
            var otherKeyEffectiveType = Nullable.GetUnderlyingType(otherKeyColumn.PropertyType) ?? otherKeyColumn.PropertyType;
            if (thisKeyEffectiveType != otherKeyEffectiveType)
                throw new InvalidOperationException($"导航属性 '{propertyNameDisplay}' 的 ThisKey '{thisKeyColumn.PropertyName}' 和 OtherKey '{otherKeyColumn.PropertyName}' 类型不匹配。");
        }

        /// <summary>
        /// 校验单端键列四类禁配：EnumAsString/IsJson/并发令牌/转换器变形。
        /// </summary>
        private static void ThrowIfInvalidNavigationKey(ColumnMetadata column, string propertyNameDisplay, string keyName)
        {
            if (column.IsConcurrencyToken)
                throw new InvalidOperationException($"导航属性 '{propertyNameDisplay}' 的 {keyName} '{column.PropertyName}' 是并发令牌列，不能作为导航键。");

            if (column.EnumAsString)
                throw new InvalidOperationException($"导航属性 '{propertyNameDisplay}' 的 {keyName} '{column.PropertyName}' 以名称字符串存储枚举值，不能作为导航键。");

            if (column.IsJson)
                throw new InvalidOperationException($"导航属性 '{propertyNameDisplay}' 的 {keyName} '{column.PropertyName}' 以 JSON 文本存储复杂类型，不能作为导航键。");

            if (column.HasConverterTransform)
                throw new InvalidOperationException($"导航属性 '{propertyNameDisplay}' 的 {keyName} '{column.PropertyName}' 经转换器变形存储，不能作为导航键。");
        }
    }
}
