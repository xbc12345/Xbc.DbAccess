using System.Reflection;

namespace Xbc.DbAccess.Common
{
    /// <summary>
    /// 反射工具，提供成员查找等基础方法。
    /// </summary>
    internal static class ReflectionHelper
    {
        /// <summary>
        /// 查找类型上可写的公共实例成员，优先有公共 setter 的属性，其次非只读的公共字段。
        /// </summary>
        /// <param name="type">目标类型。</param>
        /// <param name="memberName">成员名。</param>
        /// <returns>匹配的可写属性或字段，不存在时返回 null。</returns>
        public static MemberInfo ResolveWritableMember(Type type, string memberName)
        {
            Guard.ThrowIfNull(type, nameof(type));
            Guard.ThrowIfNullOrWhiteSpace(memberName, nameof(memberName));

            // 先查找有公共 setter 的属性
            var property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.Instance);
            if (property != null && property.GetSetMethod(nonPublic: false) != null)
                return property;

            // 再查找非只读的公共字段
            var field = type.GetField(memberName, BindingFlags.Public | BindingFlags.Instance);
            return field != null && !field.IsInitOnly ? field : null;
        }
    }
}
