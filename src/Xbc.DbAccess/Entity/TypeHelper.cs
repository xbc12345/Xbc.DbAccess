namespace Xbc.DbAccess
{
    /// <summary>
    /// 类型工具，提供数值、日期时间、Guid 等类型域判定，泛型可枚举、匿名类型、ValueTuple 的识别，与类型显示名。
    /// </summary>
    internal static class TypeHelper
    {
        /// <summary>
        /// 各类型判定方法的共用步骤，<c>includeNullable</c> 为 true 时返回可空类型的底层类型，否则原样返回。
        /// </summary>
        private static Type GetUnderlyingType(Type type, bool includeNullable)
        {
            return includeNullable ? Nullable.GetUnderlyingType(type) ?? type : type;
        }

        /// <summary>
        /// 检查类型是否为整数类型。
        /// </summary>
        public static bool IsInteger(Type type, bool includeNullable = true)
        {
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
        public static bool IsFloating(Type type, bool includeNullable = true)
        {
            var underlyingType = GetUnderlyingType(type, includeNullable);
            return underlyingType == typeof(double) || underlyingType == typeof(float);
        }

        /// <summary>
        /// 检查类型是否为 decimal 类型。
        /// </summary>
        public static bool IsDecimal(Type type, bool includeNullable = true)
        {
            var underlyingType = GetUnderlyingType(type, includeNullable);
            return underlyingType == typeof(decimal);
        }

        /// <summary>
        /// 检查类型是否为数值类型（整数、浮点数或 decimal）。
        /// </summary>
        public static bool IsNumeric(Type type, bool includeNullable = true)
        {
            return IsInteger(type, includeNullable) ||
                   IsFloating(type, includeNullable) ||
                   IsDecimal(type, includeNullable);
        }

        /// <summary>
        /// 检查类型是否为日期时间相关类型（DateTime、DateTimeOffset 或 TimeSpan）。
        /// </summary>
        public static bool IsDateTime(Type type, bool includeNullable = true)
        {
            var underlyingType = GetUnderlyingType(type, includeNullable);
            return underlyingType == typeof(DateTime) ||
                   underlyingType == typeof(DateTimeOffset) ||
                   underlyingType == typeof(TimeSpan);
        }

        /// <summary>
        /// 检查类型是否为 Guid 类型。
        /// </summary>
        public static bool IsGuid(Type type, bool includeNullable = true)
        {
            var underlyingType = GetUnderlyingType(type, includeNullable);
            return underlyingType == typeof(Guid);
        }

        /// <summary>
        /// 检查类型是否为泛型可枚举类型（排除 <see cref="string"/>）。
        /// </summary>
        public static bool IsGenericEnumerable(Type type, out Type elementType)
        {
            // string 实现了 IEnumerable<char>，但不是本框架要处理的集合类型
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
        public static bool IsAnonymousType(Type type)
        {
            return type.Name.StartsWith("<>f__AnonymousType", StringComparison.Ordinal);
        }

        /// <summary>
        /// 检查类型是否为 System.ValueTuple 元组类型（1~8 元的泛型形态都算，8 元时第 8 泛型参数为嵌套 ValueTuple）。
        /// </summary>
        public static bool IsValueTuple(Type type)
        {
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
        /// 检查类型是否为 8 元 ValueTuple（第 8 泛型参数为嵌套 ValueTuple，无法按列位置装配）。
        /// </summary>
        public static bool IsOverLengthValueTuple(Type type)
        {
            return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTuple<,,,,,,,>);
        }

        /// <summary>
        /// 获取类型在异常消息中的显示名，可空类型显示为 "基础类型?" 而非 "Nullable`1" 内部名。
        /// </summary>
        public static string GetDisplayName(Type type)
        {
            var underlyingType = Nullable.GetUnderlyingType(type);
            return underlyingType != null ? underlyingType.Name + "?" : type.Name;
        }

        /// <summary>
        /// 整数类型位宽与符号表（Key 为位宽字节数，Value 为是否有符号），无损宽化判定的依据。
        /// </summary>
        private static readonly Dictionary<Type, KeyValuePair<int, bool>> IntegralRanks = new Dictionary<Type, KeyValuePair<int, bool>>
        {
            [typeof(sbyte)] = new KeyValuePair<int, bool>(1, true),
            [typeof(byte)] = new KeyValuePair<int, bool>(1, false),
            [typeof(short)] = new KeyValuePair<int, bool>(2, true),
            [typeof(ushort)] = new KeyValuePair<int, bool>(2, false),
            [typeof(int)] = new KeyValuePair<int, bool>(4, true),
            [typeof(uint)] = new KeyValuePair<int, bool>(4, false),
            [typeof(long)] = new KeyValuePair<int, bool>(8, true),
            [typeof(ulong)] = new KeyValuePair<int, bool>(8, false),
        };

        /// <summary>
        /// 判断源整数类型的值是否能无损装进目标整数类型（true 表示可直接转换，不会溢出或丢值）。
        /// </summary>
        public static bool IsLosslessIntegralWidening(Type source, Type target)
        {
            var s = IntegralRanks[source];
            var t = IntegralRanks[target];

            // 同号（值域随位宽嵌套）：位宽不缩即安全，如 int → long、byte → ushort
            if (s.Value == t.Value)
                return t.Key >= s.Key;

            // 跨符号：有符号源 → 无符号目标，负值无处安放，永不无损
            if (s.Value)
                return false;

            // 跨符号：无符号源 → 有符号目标，目标一位作符号、正数空间减半，须位宽更宽：
            // uint → long（8 > 4）宽化；uint → int（4 > 4 不成立）不是，3e9 超出 int 范围
            return t.Key > s.Key;
        }

        /// <summary>
        /// 判断泛型数值是否带非零小数部分，仅 double/float/decimal 参与判定，整数源恒为 false。
        /// </summary>
        public static bool HasNonZeroFraction<TSource>(TSource value)
            where TSource : struct
        {
            if (typeof(TSource) == typeof(double))
            {
                var d = (double)(object)value;
                return d != Math.Truncate(d);
            }

            if (typeof(TSource) == typeof(float))
            {
                var f = (float)(object)value;
                return f != Math.Truncate(f);
            }

            if (typeof(TSource) == typeof(decimal))
            {
                var m = (decimal)(object)value;
                return m != Math.Truncate(m);
            }

            return false;
        }
    }
}
