namespace Xbc.DbAccess.Common
{
    /// <summary>
    /// 类型判断工具。
    /// </summary>
    internal static class TypeHelper
    {
        /// <summary>
        /// 数值类判定的共用步骤，<c>includeNullable</c> 为 true 时返回可空类型的底层类型，否则原样返回。
        /// </summary>
        /// <param name="type">要检查的类型。</param>
        /// <param name="includeNullable">是否包含可空类型。</param>
        /// <returns>参与判定的实际类型。</returns>
        private static Type GetUnderlyingType(Type type, bool includeNullable)
        {
            return includeNullable ? Nullable.GetUnderlyingType(type) ?? type : type;
        }

        /// <summary>
        /// 检查类型是否为整数类型。
        /// </summary>
        /// <param name="type">要检查的类型。</param>
        /// <param name="includeNullable">是否包含可空类型。</param>
        /// <returns>是整数类型时返回 true。</returns>
        public static bool IsInteger(Type type, bool includeNullable = true)
        {
            Guard.ThrowIfNull(type, nameof(type));

            var underlyingType = GetUnderlyingType(type, includeNullable);
            return underlyingType == typeof(int) ||
                   underlyingType == typeof(long) ||
                   underlyingType == typeof(short) ||
                   underlyingType == typeof(byte) ||
                   underlyingType == typeof(uint) ||
                   underlyingType == typeof(ulong) ||
                   underlyingType == typeof(ushort) ||
                   underlyingType == typeof(sbyte);
        }

        /// <summary>
        /// 检查类型是否为浮点数类型。
        /// </summary>
        /// <param name="type">要检查的类型。</param>
        /// <param name="includeNullable">是否包含可空类型。</param>
        /// <returns>是浮点数类型时返回 true。</returns>
        public static bool IsFloating(Type type, bool includeNullable = true)
        {
            Guard.ThrowIfNull(type, nameof(type));

            var underlyingType = GetUnderlyingType(type, includeNullable);
            return underlyingType == typeof(double) || underlyingType == typeof(float);
        }

        /// <summary>
        /// 检查类型是否为 decimal 类型。
        /// </summary>
        /// <param name="type">要检查的类型。</param>
        /// <param name="includeNullable">是否包含可空类型。</param>
        /// <returns>是 decimal 类型时返回 true。</returns>
        public static bool IsDecimal(Type type, bool includeNullable = true)
        {
            Guard.ThrowIfNull(type, nameof(type));

            var underlyingType = GetUnderlyingType(type, includeNullable);
            return underlyingType == typeof(decimal);
        }

        /// <summary>
        /// 检查类型是否为数值类型（整数、浮点数或 decimal）。
        /// </summary>
        /// <param name="type">要检查的类型。</param>
        /// <param name="includeNullable">是否包含可空类型。</param>
        /// <returns>是数值类型时返回 true。</returns>
        public static bool IsNumeric(Type type, bool includeNullable = true)
        {
            return IsInteger(type, includeNullable) ||
                   IsFloating(type, includeNullable) ||
                   IsDecimal(type, includeNullable);
        }

        /// <summary>
        /// 检查类型是否为日期时间相关类型（DateTime、DateTimeOffset 或 TimeSpan）。
        /// </summary>
        /// <param name="type">要检查的类型。</param>
        /// <param name="includeNullable">是否包含可空类型。</param>
        /// <returns>是日期时间类型时返回 true。</returns>
        public static bool IsDateTime(Type type, bool includeNullable = true)
        {
            Guard.ThrowIfNull(type, nameof(type));

            var underlyingType = GetUnderlyingType(type, includeNullable);
            return underlyingType == typeof(DateTime) ||
                   underlyingType == typeof(DateTimeOffset) ||
                   underlyingType == typeof(TimeSpan);
        }

        /// <summary>
        /// 检查类型是否为 Guid 类型。
        /// </summary>
        /// <param name="type">要检查的类型。</param>
        /// <param name="includeNullable">是否包含可空类型。</param>
        /// <returns>是 Guid 类型时返回 true。</returns>
        public static bool IsGuid(Type type, bool includeNullable = true)
        {
            Guard.ThrowIfNull(type, nameof(type));

            var underlyingType = GetUnderlyingType(type, includeNullable);
            return underlyingType == typeof(Guid);
        }

        /// <summary>
        /// 检查类型是否为泛型可枚举类型（排除 <see cref="string"/>）。
        /// </summary>
        /// <param name="type">要检查的类型。</param>
        /// <param name="elementType">泛型元素类型，未命中时为 null。</param>
        /// <returns>是泛型可枚举类型时返回 true。</returns>
        public static bool IsGenericEnumerable(Type type, out Type elementType)
        {
            Guard.ThrowIfNull(type, nameof(type));

            // string 实现了 IEnumerable<char>，但不是集合类型
            if (type == typeof(string))
            {
                elementType = null;
                return false;
            }

            // 类型自身为 IEnumerable<T> 时 GetInterfaces 不含自身，需先查自身；
            // 实现 IEnumerable<T> 的接口（如 IReadOnlyList<T>）仍由 GetInterfaces 匹配
            Type enumerableType;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                enumerableType = type;
            else
                enumerableType = type.GetInterfaces().FirstOrDefault(x => x.IsGenericType && x.GetGenericTypeDefinition() == typeof(IEnumerable<>));

            if (enumerableType != null)
            {
                elementType = enumerableType.GetGenericArguments().FirstOrDefault();
                return true;
            }
            else
            {
                elementType = null;
                return false;
            }
        }

        /// <summary>
        /// 检查类型是否为匿名类型（编译器生成的类型）。
        /// </summary>
        /// <param name="type">要检查的类型。</param>
        /// <returns>是匿名类型时返回 true。</returns>
        public static bool IsAnonymousType(Type type)
        {
            Guard.ThrowIfNull(type, nameof(type));
            return type.Name.StartsWith("<>f__AnonymousType", StringComparison.Ordinal);
        }

        /// <summary>
        /// 检查类型是否为 System.ValueTuple 元组类型（1~8 元的泛型形态均算，8 元时第 8 泛型参数为嵌套 ValueTuple）。
        /// <para>以泛型定义精确比较判定，按类型名前缀或 struct 判定均不可靠；非泛型的 0 元 ValueTuple 不视为元组。</para>
        /// </summary>
        /// <param name="type">要检查的类型。</param>
        /// <returns>是 ValueTuple 元组类型时返回 true。</returns>
        public static bool IsValueTuple(Type type)
        {
            Guard.ThrowIfNull(type, nameof(type));

            if (!type.IsValueType || !type.IsGenericType)
                return false;

            var definition = type.GetGenericTypeDefinition();
            return definition == typeof(ValueTuple<>) ||
                   definition == typeof(ValueTuple<,>) ||
                   definition == typeof(ValueTuple<,,>) ||
                   definition == typeof(ValueTuple<,,,>) ||
                   definition == typeof(ValueTuple<,,,,>) ||
                   definition == typeof(ValueTuple<,,,,,>) ||
                   definition == typeof(ValueTuple<,,,,,,>) ||
                   definition == typeof(ValueTuple<,,,,,,,>);
        }

        /// <summary>
        /// 检查类型是否为 8 元 ValueTuple（TRest 嵌套形态），按列位置装配时构造函数第 8 参是嵌套元组而非第 8 个元素，无法支持。
        /// </summary>
        /// <param name="type">要检查的类型。</param>
        /// <returns>是 8 元元组时返回 true。</returns>
        public static bool IsOverLengthValueTuple(Type type)
        {
            return IsValueTuple(type) && type.GetGenericArguments().Length == 8;
        }
    }
}
