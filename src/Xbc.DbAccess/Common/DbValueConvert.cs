using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Net;

namespace Xbc.DbAccess.Common
{
    /// <summary>
    /// 数据库值转换工具，在 <see cref="Convert.ChangeType(object,Type)"/> 基础上内置常用类型解析器并支持注册自定义解析器，适合手写 SQL 标量结果的类型转换。
    /// <para>注意：不拦截有损转换（如小数转整数会直接舍入，3.7 → 4），转换是否合理由调用方保证。</para>
    /// </summary>
    public static class DbValueConvert
    {
        /// <summary>
        /// 内置的类型解析器。
        /// </summary>
        private static readonly ConcurrentDictionary<Type, Func<object, object>> parsers = new ConcurrentDictionary<Type, Func<object, object>>
        {
            [typeof(DateTime)] = v =>
                {
                    // DateTimeOffset 来源（如 timestamptz 标量）取其 UTC 时间，与 GetDateTime 读 timestamptz 返回 UTC 的行为一致
                    return v is DateTimeOffset dto
                        ? dto.UtcDateTime
                        : DateTime.Parse(v.ToString(), CultureInfo.InvariantCulture);
                },
            [typeof(DateTimeOffset)] = v =>
                {
                    // 经构造函数转换可保留 DateTime 的 Kind，Utc 按偏移 0 处理，Local/Unspecified 按本机偏移；
                    // 若先转字符串再解析会丢失 Kind，Utc 值在本机非 UTC 时区时会被平移
                    return v is DateTime dt
                        ? new DateTimeOffset(dt)
                        : DateTimeOffset.Parse(v.ToString(), CultureInfo.InvariantCulture);
                },
            [typeof(TimeSpan)] = v => TimeSpan.Parse(v.ToString(), CultureInfo.InvariantCulture),
            [typeof(Guid)] = v =>
                {
                    return v is byte[] bytes && bytes.Length == 16
                        ? new Guid(bytes)
                        : Guid.Parse(v.ToString());
                },
            [typeof(IPAddress)] = v => IPAddress.Parse(v.ToString()),
            [typeof(Uri)] = v => new Uri(v.ToString(), UriKind.RelativeOrAbsolute),
            [typeof(Version)] = v => Version.Parse(v.ToString()),
        };

        /// <summary>
        /// 记录内置解析器覆盖的类型，仅这些类型允许经 <see cref="AddParser"/> 重新注册，其余 IConvertible 类型不允许。
        /// </summary>
        private static readonly HashSet<Type> builtInParserTypes = new HashSet<Type>(parsers.Keys);

        /// <summary>
        /// 添加自定义类型解析器，有内置解析器的类型（如 <see cref="DateTime"/>）允许覆盖注册，其余已实现 <see cref="IConvertible"/> 的类型不允许。
        /// </summary>
        /// <param name="type">目标类型。</param>
        /// <param name="parser">解析函数。</param>
        public static void AddParser(Type type, Func<object, object> parser)
        {
            Guard.ThrowIfNull(type, nameof(type));

            if (typeof(IConvertible).IsAssignableFrom(type) && !builtInParserTypes.Contains(type))
                throw new ArgumentException($"不支持为实现了 'IConvertible' 接口且无内置解析器的类型 '{type}' 添加自定义解析器。", nameof(type));

            parsers[type] = parser ?? throw new ArgumentNullException(nameof(parser));
        }

        /// <summary>
        /// 移除类型解析器，内置解析器移除后可经 <see cref="AddParser"/> 重新注册恢复。
        /// </summary>
        /// <param name="type">要移除的类型。</param>
        public static void RemoveParser(Type type)
        {
            Guard.ThrowIfNull(type, nameof(type));
            parsers.TryRemove(type, out _);
        }

        /// <summary>
        /// 将数据库值转换为指定类型，使用不变文化 <see cref="CultureInfo.InvariantCulture"/> 作为格式提供程序。
        /// <para>注意：小数转整数等有损转换不做拦截（如 3.7 → 4），转换是否合理由调用方保证。</para>
        /// </summary>
        /// <typeparam name="T">目标类型。</typeparam>
        /// <param name="value">要转换的值。</param>
        /// <returns>转换后的值。</returns>
        /// <exception cref="InvalidCastException">无法转换时抛出。</exception>
        public static T ChangeType<T>(object value)
        {
            return (T)ChangeType(value, typeof(T), CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 将数据库值转换为指定类型，使用指定的格式提供程序。
        /// <para>注意：小数转整数等有损转换不做拦截（如 3.7 → 4），转换是否合理由调用方保证。</para>
        /// </summary>
        /// <typeparam name="T">目标类型。</typeparam>
        /// <param name="value">要转换的值。</param>
        /// <param name="provider">格式提供程序。</param>
        /// <returns>转换后的值。</returns>
        /// <exception cref="InvalidCastException">无法转换时抛出。</exception>
        public static T ChangeType<T>(object value, IFormatProvider provider)
        {
            return (T)ChangeType(value, typeof(T), provider);
        }

        /// <summary>
        /// 将数据库值转换为指定类型，使用不变文化 <see cref="CultureInfo.InvariantCulture"/> 作为格式提供程序。
        /// <para>注意：小数转整数等有损转换不做拦截（如 3.7 → 4），转换是否合理由调用方保证。</para>
        /// </summary>
        /// <param name="value">要转换的值。</param>
        /// <param name="targetType">目标类型。</param>
        /// <returns>转换后的值。</returns>
        /// <exception cref="InvalidCastException">无法转换时抛出。</exception>
        public static object ChangeType(object value, Type targetType)
        {
            return ChangeType(value, targetType, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 将数据库值转换为指定类型，使用指定的格式提供程序。
        /// <para>注意：小数转整数等有损转换不做拦截（如 3.7 → 4），转换是否合理由调用方保证。</para>
        /// </summary>
        /// <param name="value">要转换的值。</param>
        /// <param name="targetType">目标类型。</param>
        /// <param name="provider">格式提供程序。</param>
        /// <returns>转换后的值。</returns>
        /// <exception cref="InvalidCastException">无法转换时抛出。</exception>
        public static object ChangeType(object value, Type targetType, IFormatProvider provider)
        {
            Guard.ThrowIfNull(targetType, nameof(targetType));

            // 目标类型为 object 时原样返回
            if (targetType == typeof(object))
                return value;

            // 处理可空类型
            Type underlyingType = Nullable.GetUnderlyingType(targetType);
            Type conversionType = underlyingType ?? targetType;
            bool isNullable = underlyingType != null;

            // 处理 null 值
            if (value == null)
            {
                if (conversionType == typeof(DBNull))
                    return DBNull.Value;
                else if (!conversionType.IsValueType || isNullable)
                    return null;
                else
                    throw new InvalidCastException($"无法将 null 转换为类型 '{targetType}'。");
            }

            // 值已是目标类型时原样返回
            if (value.GetType() == conversionType)
                return value;

            // 处理 DBNull
            if (value is DBNull)
            {
                if (conversionType == typeof(string))
                    return null;
                else if (isNullable)
                    return null;
                else
                    throw new InvalidCastException($"无法将 DBNull 转换为类型 '{targetType}'。");
            }

            // 空字符串对可空类型视为 null，非可空类型继续走正常转换（可能抛出异常）
            if (isNullable && value is string str && string.IsNullOrEmpty(str))
                return null;

            // 1. 枚举类型
            if (conversionType.IsEnum)
                return Enum.Parse(conversionType, value.ToString(), true);

            // 2. 内置解析器
            if (parsers.TryGetValue(conversionType, out var parser))
                return parser(value);

            // 3. TypeConverter
            var converter = TypeDescriptor.GetConverter(conversionType);
            if (converter != null && converter.CanConvertFrom(value.GetType()))
                return converter.ConvertFrom(value);

            // 4. 标准 Convert.ChangeType
            return Convert.ChangeType(value, conversionType, provider);
        }
    }
}
