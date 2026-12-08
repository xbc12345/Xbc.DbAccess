using System.Linq.Expressions;
using System.Reflection;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 反射工具，提供成员查找与属性读写委托编译等基础方法。
    /// </summary>
    internal static class ReflectionHelper
    {
        /// <summary>
        /// 查找类型上可写的公共实例成员，优先查找有公共 setter 的属性，其次查找非只读的公共字段。
        /// </summary>
        /// <param name="type">目标类型。</param>
        /// <param name="memberName">成员名。</param>
        /// <returns>匹配的可写属性或字段，不存在时返回 null。</returns>
        public static MemberInfo ResolveWritableMember(Type type, string memberName)
        {
            Guard.ThrowIfNull(type, nameof(type));
            Guard.ThrowIfNullOrWhiteSpace(memberName, nameof(memberName));

            var property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.Instance);
            if (property != null && property.GetSetMethod(nonPublic: false) != null)
                return property;

            var field = type.GetField(memberName, BindingFlags.Public | BindingFlags.Instance);
            return field != null && !field.IsInitOnly ? field : null;
        }

        /// <summary>
        /// 编译属性的 object 签名读取委托，替代热路径上的反射 GetValue。
        /// <para>编译产物等价于 <c>instance => (object)((T)instance).Property</c>；值类型属性读取后装箱为 object（object 签名的固有成本）。</para>
        /// <para>实例按 DeclaringType 转换而非实体类型，属性声明在基类上时派生类实例转到基类引用后同样可访问。</para>
        /// </summary>
        /// <param name="property">目标属性。</param>
        /// <returns>编译后的读取委托。</returns>
        public static Func<object, object> CompilePropertyGetter(PropertyInfo property)
        {
            var instanceParameter = Expression.Parameter(typeof(object), "instance");
            var castInstance = Expression.Convert(instanceParameter, property.DeclaringType);
            var getterBody = Expression.Convert(Expression.Property(castInstance, property), typeof(object));
            return Expression.Lambda<Func<object, object>>(getterBody, instanceParameter).Compile();
        }

        /// <summary>
        /// 编译属性的 object 签名写入委托，替代热路径上的反射 SetValue。
        /// <para>编译产物等价于 <c>(instance, value) => ((T)instance).Property = (TProperty)value</c>，传入值按属性类型拆箱/转换。</para>
        /// <para>实例按 DeclaringType 转换的理由与 <see cref="CompilePropertyGetter"/> 一致。</para>
        /// </summary>
        /// <param name="property">目标属性。</param>
        /// <returns>编译后的写入委托。</returns>
        public static Action<object, object> CompilePropertySetter(PropertyInfo property)
        {
            var instanceParameter = Expression.Parameter(typeof(object), "instance");
            var valueParameter = Expression.Parameter(typeof(object), "value");
            var castInstance = Expression.Convert(instanceParameter, property.DeclaringType);
            var setterBody = Expression.Assign(
                Expression.Property(castInstance, property),
                Expression.Convert(valueParameter, property.PropertyType));
            return Expression.Lambda<Action<object, object>>(setterBody, instanceParameter, valueParameter).Compile();
        }
    }
}
