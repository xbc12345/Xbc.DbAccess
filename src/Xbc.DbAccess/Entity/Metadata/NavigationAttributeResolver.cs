using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 导航特性解析器，将实体属性的 [Navigation] 特性标注装配为导航元数据。
    /// </summary>
    internal static class NavigationAttributeResolver
    {
        /// <summary>
        /// 解析属性的 [Navigation] 特性标注，装配属性对应的导航元数据。
        /// </summary>
        /// <param name="entityMetadata">本方实体的元数据。</param>
        /// <param name="property">待装配的属性。</param>
        /// <returns>导航元数据，属性未标记 [Navigation] 时为 null。</returns>
        internal static NavigationMetadata Resolve(EntityMetadata entityMetadata, PropertyInfo property)
        {
            var navAttr = property.GetCustomAttribute<NavigationAttribute>();
            if (navAttr == null)
                return null;

            return NavigationMetadataBuilder.Build(entityMetadata, property, navAttr.ThisKey, navAttr.OtherKey);
        }
    }
}
