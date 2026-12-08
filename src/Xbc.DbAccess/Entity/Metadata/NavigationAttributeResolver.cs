using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 导航特性解析器，解析实体属性上的 [Navigation] 特性标注并装配导航元数据。
    /// </summary>
    internal static class NavigationAttributeResolver
    {
        /// <summary>
        /// 解析属性的 [Navigation] 特性标注，构建导航属性对应的元数据。
        /// </summary>
        /// <param name="entityMetadata">本方实体的元数据。</param>
        /// <param name="property">导航属性信息。</param>
        /// <returns>导航元数据，属性未标记 [Navigation] 时为 null。</returns>
        internal static NavigationMetadata Resolve(EntityMetadata entityMetadata, PropertyInfo property)
        {
            var navAttr = property.GetCustomAttribute<NavigationAttribute>();
            if (navAttr == null)
                return null;

            // 特性互斥（[Navigation] 与其他映射特性至多其一）由列侧 ColumnAttributeResolver.ValidateAttributeExclusivity 统一校验
            return NavigationMetadataBuilder.Build(entityMetadata, property, navAttr.ThisKey, navAttr.OtherKey);
        }
    }
}
