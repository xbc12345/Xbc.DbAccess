using System.Reflection;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 导航元数据构建器，解析导航关系形态（1:1/1:N）、对方实体与键映射并构建不可变元数据实例（声明来源无关：特性解析经 <see cref="NavigationAttributeResolver"/>）。
    /// </summary>
    internal static class NavigationMetadataBuilder
    {
        /// <summary>
        /// 解析导航属性的关系形态与键映射，构建不可变的导航元数据实例。
        /// </summary>
        /// <param name="entityMetadata">本方实体的元数据。</param>
        /// <param name="property">导航属性信息。</param>
        /// <param name="thisKey">声明的本方键属性名，null/空时走约定推断。</param>
        /// <param name="otherKey">声明的对方键属性名，null/空时走约定推断。</param>
        internal static NavigationMetadata Build(EntityMetadata entityMetadata, PropertyInfo property, string thisKey, string otherKey)
        {
            var entityType = entityMetadata.EntityType;
            var propertyNameDisplay = $"{entityType}.{property.Name}";

            // 解析导航形态（1:1 引用 / 1:N 集合）与对方类型（1:1 为实体类型，1:N 为集合元素类型）
            var (navigationType, targetType) = ResolveNavigationType(property, propertyNameDisplay);

            // 验证对方类型是否为有效的实体类型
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

            // 1:1 显式指定的 ThisKey 命中主键视为共享主键模式放行，提示使该模式启用可见（推断的误配已由 InferThisKey 拦截）；
            // 1:N 主键即约定默认，显式写出属正常配置，不提示
            if (navigationType == NavigationType.OneToOne && !string.IsNullOrEmpty(thisKey) && thisKeyColumn.IsPrimaryKey)
                DbAccessDiagnosticLog.Warn(nameof(NavigationMetadataBuilder),
                    "导航属性 '{DisplayName}' 的 ThisKey '{ThisKey}' 命中本方主键，按共享主键 1:1 模式处理（主键即外键，本方键列为默认值时写路径将回填对方键值）。",
                    propertyNameDisplay, thisKey);

            // 校验两端键列（转换器禁用 + 类型匹配）
            ValidateNavigationKeys(thisKeyColumn, otherKeyColumn, propertyNameDisplay);

            // 构建不可变的导航元数据实例（全部依赖已备齐；TargetEntityMetadata 构建后可能被缓存层规范化重指）
            return new NavigationMetadata(property, navigationType, targetType, targetMetadata, thisKeyColumn, otherKeyColumn);
        }

        /// <summary>
        /// 解析导航属性的形态与对方类型，集合属性（非 string）判定 1:N 集合并返回元素类型，否则判定 1:1 引用返回属性类型本身。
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
                    throw new InvalidOperationException(
                        $"导航属性 '{propertyNameDisplay}' 的集合类型 '{propertyType}' 不受支持，" +
                        $"请使用 List<T> 或可被 List<T> 赋值的泛型接口（如 IList<T>、ICollection<T>）。");
                }

                return (NavigationType.OneToMany, elementType);
            }

            return (NavigationType.OneToOne, propertyType);
        }

        /// <summary>
        /// 推断本方的键属性（ThisKey），1:N 集合取本方主键，1:1 引用取本方中名为 "{导航属性名}Id" 的外键。
        /// </summary>
        /// <param name="entityMetadata">本方实体的元数据。</param>
        /// <param name="property">导航属性信息，用于构造约定外键名。</param>
        /// <param name="navigationType">导航类型。</param>
        /// <param name="propertyNameDisplay">导航属性显示名，用于异常消息。</param>
        private static ColumnMetadata InferThisKey(EntityMetadata entityMetadata, PropertyInfo property, NavigationType navigationType, string propertyNameDisplay)
        {
            if (navigationType == NavigationType.OneToMany)
            {
                if (entityMetadata.PrimaryKey == null)
                    throw new InvalidOperationException(
                        $"导航属性 '{propertyNameDisplay}' 为 1:N 集合，但本方实体未定义主键，" +
                        $"请定义主键或用 [Navigation(ThisKey = \"...\")] 显式指定本方键。");

                return entityMetadata.PrimaryKey;
            }
            else
            {
                var inferredThisKey = $"{property.Name}Id";
                var thisKeyColumn = entityMetadata.GetColumn(inferredThisKey);
                if (thisKeyColumn == null)
                {
                    throw new InvalidOperationException(
                        $"导航属性 '{propertyNameDisplay}' 的 1:1 引用外键属性 '{inferredThisKey}' 未找到，" +
                        $"请使用 [Navigation(ThisKey = \"...\", OtherKey = \"...\")] 显式指定。");
                }

                // 约定推断命中本方主键（自引用场景下 "{导航属性名}Id" 恰为主键名）：
                // 该列是主键而非外键，装配会以本方主键匹配引用导致错误结果，构建期即报出
                if (thisKeyColumn.IsPrimaryKey)
                {
                    throw new InvalidOperationException(
                        $"导航属性 '{propertyNameDisplay}' 的 1:1 约定推断命中了本方主键 '{thisKeyColumn.PropertyName}'（自引用场景下该列是主键而非外键），" +
                        $"请使用 [Navigation(ThisKey = \"...\", OtherKey = \"...\")] 显式指定外键。");
                }

                return thisKeyColumn;
            }
        }

        /// <summary>
        /// 推断对方实体的键属性（OtherKey），1:N 集合取对方中名为 "{本方类型名}Id" 的外键，1:1 引用取对方主键。
        /// </summary>
        /// <param name="entityType">本方实体类型，用于构造约定外键名。</param>
        /// <param name="navigationType">导航类型。</param>
        /// <param name="targetMetadata">对方实体的元数据。</param>
        /// <param name="propertyNameDisplay">导航属性显示名，用于异常消息。</param>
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
                       $"导航属性 '{propertyNameDisplay}' 的 1:N 集合外键属性 '{targetType}.{inferredForeignKey}' 未找到，" +
                       $"请使用 [Navigation(ThisKey = \"...\", OtherKey = \"...\")] 显式指定。");
                }

                // 约定推断命中对方实体的主键（自引用场景下 "{本方类型名}Id" 恰为对方主键名）：
                // 该列是对方主键而非外键，装配会把本方实体自身作为唯一匹配元素，构建期即报出
                if (foreignKeyColumn.IsPrimaryKey)
                {
                    throw new InvalidOperationException(
                        $"导航属性 '{propertyNameDisplay}' 的 1:N 约定推断命中了对方实体 '{targetType}' 的主键 '{foreignKeyColumn.PropertyName}'（自引用场景下该列是主键而非外键），" +
                        $"请使用 [Navigation(ThisKey = \"...\", OtherKey = \"...\")] 显式指定外键。");
                }

                return foreignKeyColumn;
            }
            else
            {
                if (targetMetadata.PrimaryKey == null)
                    throw new InvalidOperationException(
                        $"导航属性 '{propertyNameDisplay}' 为 1:1 引用，但对方实体 '{targetType}' 未定义主键，" +
                        $"请定义主键或用 [Navigation(OtherKey = \"...\")] 显式指定对方键。");

                return targetMetadata.PrimaryKey;
            }
        }

        /// <summary>
        /// 在本方实体中查找 ThisKey 对应的列元数据。
        /// </summary>
        /// <param name="entityMetadata">本方实体的元数据。</param>
        /// <param name="thisKey">ThisKey 属性名。</param>
        /// <param name="propertyNameDisplay">导航属性显示名，用于异常消息。</param>
        private static ColumnMetadata FindThisKeyColumn(EntityMetadata entityMetadata, string thisKey, string propertyNameDisplay)
        {
            var column = entityMetadata.GetColumn(thisKey);
            if (column == null)
                throw new InvalidOperationException(
                    $"导航属性 '{propertyNameDisplay}' 的 ThisKey '{thisKey}' 未找到对应的属性，" +
                    $"请检查 [Navigation(ThisKey = ...)] 指定的属性名。");

            return column;
        }

        /// <summary>
        /// 在对方实体中查找 OtherKey 对应的列元数据。
        /// </summary>
        /// <param name="targetMetadata">对方实体的元数据。</param>
        /// <param name="otherKey">OtherKey 属性名。</param>
        /// <param name="propertyNameDisplay">导航属性显示名，用于异常消息。</param>
        private static ColumnMetadata FindOtherKeyColumn(EntityMetadata targetMetadata, string otherKey, string propertyNameDisplay)
        {
            var column = targetMetadata.GetColumn(otherKey);
            if (column == null)
                throw new InvalidOperationException(
                    $"导航属性 '{propertyNameDisplay}' 的 OtherKey '{otherKey}' 在类型 '{targetMetadata.EntityType}' 中未找到对应的属性，" +
                    $"请检查 [Navigation(OtherKey = ...)] 指定的属性名。");

            return column;
        }

        /// <summary>
        /// 校验导航两端键列的配置兼容性。
        /// </summary>
        /// <remarks>
        /// <para>键列禁配以下四类（均抛 <see cref="InvalidOperationException"/>）：</para>
        /// <list type="bullet">
        /// <item><b>EnumAsString</b>：参数化形态为名称字符串，与对方键列存储形态（数值）不一致而静默不命中。</item>
        /// <item><b>IsJson</b>：键的语义是单值等值匹配，复杂类型 JSON 值无键语义。</item>
        /// <item><b>IsConcurrencyToken</b>：框架乐观锁专用的版本标记，而非关系键。</item>
        /// <item><b>转换器变形</b>（列级显式配置与全局按类型注册，经 <see cref="ColumnMetadata.HasConverterTransform"/> 一并判定）：
        /// 外键值会在属性赋值（SetValue）和数据库参数（GetValueForDb）两个场景间流转，应用转换器会导致两者不一致，
        /// 破坏外键同步与导航装配的正确性；角色列（主键/并发令牌/自增）的值在写读两侧均短路排除全局转换器（原样存储），
        /// 普通键列则会应用全局转换器（存储值变形），两端键列存储域分裂会使导航 IN 查询永不命中而静默为空，构建期显式拦截。</item>
        /// </list>
        /// <para>两端键的 CLR 类型必须一致（可空包装视为与其基础类型一致）：导航装配按键值装箱相等匹配，
        /// int 主键配 long 外键等类型不匹配会静默装配失败（1:N 集合为空、1:1 引用为 null）。</para>
        /// </remarks>
        /// <param name="thisKeyColumn">本方键列。</param>
        /// <param name="otherKeyColumn">对方键列。</param>
        /// <param name="propertyNameDisplay">导航属性显示名，用于异常消息。</param>
        private static void ValidateNavigationKeys(ColumnMetadata thisKeyColumn, ColumnMetadata otherKeyColumn, string propertyNameDisplay)
        {
            ThrowIfInvalidNavigationKey(thisKeyColumn, propertyNameDisplay, "ThisKey");
            ThrowIfInvalidNavigationKey(otherKeyColumn, propertyNameDisplay, "OtherKey");

            var thisKeyEffectiveType = Nullable.GetUnderlyingType(thisKeyColumn.PropertyType) ?? thisKeyColumn.PropertyType;
            var otherKeyEffectiveType = Nullable.GetUnderlyingType(otherKeyColumn.PropertyType) ?? otherKeyColumn.PropertyType;
            if (thisKeyEffectiveType != otherKeyEffectiveType)
                throw new InvalidOperationException(
                    $"导航属性 '{propertyNameDisplay}' 的键类型不匹配，ThisKey '{thisKeyColumn.PropertyName}' 为 {TypeHelper.GetDisplayName(thisKeyColumn.PropertyType)}，" +
                    $"OtherKey '{otherKeyColumn.PropertyName}' 为 {TypeHelper.GetDisplayName(otherKeyColumn.PropertyType)}，请统一其中一端键属性的类型。");
        }

        /// <summary>
        /// 校验单端键列的存储形态与角色合法性，EnumAsString/IsJson/并发令牌/转换器变形四类键列禁配，命中即抛 <see cref="InvalidOperationException"/>。
        /// </summary>
        /// <param name="column">本端键列。</param>
        /// <param name="propertyNameDisplay">导航属性显示名，用于异常消息。</param>
        /// <param name="keyName">键端名（ThisKey/OtherKey）。</param>
        private static void ThrowIfInvalidNavigationKey(ColumnMetadata column, string propertyNameDisplay, string keyName)
        {
            if (column.IsConcurrencyToken)
                throw new InvalidOperationException($"导航属性 '{propertyNameDisplay}' 的 {keyName} '{column.PropertyName}' 是并发令牌列，由框架乐观锁专用管理，无键语义，请更换键列类型。");

            if (column.EnumAsString)
                throw new InvalidOperationException($"导航属性 '{propertyNameDisplay}' 的 {keyName} '{column.PropertyName}' 以名称字符串存储，与对方键存储形态不一致会静默不命中，请移除 EnumAsString 配置或更换键列类型。");

            if (column.IsJson)
                throw new InvalidOperationException($"导航属性 '{propertyNameDisplay}' 的 {keyName} '{column.PropertyName}' 复杂类型 JSON 值无键语义，请移除 IsJson 配置或更换键列类型。");

            if (column.HasConverterTransform)
                throw new InvalidOperationException(
                    $"导航属性 '{propertyNameDisplay}' 的 {keyName} '{column.PropertyName}' 经转换器变形存储，" +
                    "两端键列存储域分裂会使导航查询静默不命中，请移除列级或全局转换器配置，或更换键列类型。");
        }
    }
}
