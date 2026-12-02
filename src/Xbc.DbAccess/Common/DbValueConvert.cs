using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Net;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 数据库值转换工具，在 <see cref="Convert.ChangeType(object,Type)"/> 基础上内置常用类型解析器并支持注册自定义解析器，
    /// 承接框架内标量取值的类型转换（ExecuteScalarAsync、参数回读、DataRow 取值等）；
    /// 提供程序原生强类型读取（DbDataReader 的 GetXxx 与 GetFieldValue）不经本类。
    /// <para>注意：有损转换不拦截（如小数转整数会直接舍入，3.7 → 4），转换是否合理由调用方保证。</para>
    /// </summary>
    public static class DbValueConvert
    {
        /// <summary>
        /// 内置的类型解析器，第二参数为调用方指定的解析格式，解析器不支持或该次转换未指定时为 null。
        /// </summary>
        private static readonly ConcurrentDictionary<Type, Func<object, string, object>> parsers = new ConcurrentDictionary<Type, Func<object, string, object>>
        {
            [typeof(DateTime)] = (v, f) =>
                {
                    // DateTimeOffset 来源（如 timestamptz 标量）取其 UTC 时间，与 GetDateTime 读 timestamptz 返回 UTC 的行为一致
                    if (v is DateTimeOffset dto)
                        return dto.UtcDateTime;

                    return f != null
                        ? DateTime.ParseExact(v.ToString(), f, CultureInfo.InvariantCulture)
                        : DateTime.Parse(v.ToString(), CultureInfo.InvariantCulture);
                },
            [typeof(DateTimeOffset)] = (v, f) =>
                {
                    // 经构造函数转换可保留 DateTime 的 Kind，Utc 按偏移 0 处理，Local/Unspecified 按本机偏移；
                    // 若先转字符串再解析会丢失 Kind，Utc 值在本机非 UTC 时区时会被平移
                    if (v is DateTime dt)
                        return new DateTimeOffset(dt);

                    return f != null
                        ? DateTimeOffset.ParseExact(v.ToString(), f, CultureInfo.InvariantCulture)
                        : DateTimeOffset.Parse(v.ToString(), CultureInfo.InvariantCulture);
                },
            [typeof(TimeSpan)] = (v, f) =>
                {
                    return f != null
                        ? TimeSpan.ParseExact(v.ToString(), f, CultureInfo.InvariantCulture)
                        : TimeSpan.Parse(v.ToString(), CultureInfo.InvariantCulture);
                },
            [typeof(Guid)] = (v, _) =>
                {
                    return v is byte[] bytes && bytes.Length == 16
                        ? new Guid(bytes)
                        : Guid.Parse(v.ToString());
                },
            [typeof(IPAddress)] = (v, _) => IPAddress.Parse(v.ToString()),
            [typeof(Uri)] = (v, _) => new Uri(v.ToString(), UriKind.RelativeOrAbsolute),
            [typeof(Version)] = (v, _) => Version.Parse(v.ToString()),
        };

        /// <summary>
        /// 记录内置解析器覆盖的类型，仅这些类型允许经 <see cref="AddParser"/> 重新注册，其余 IConvertible 类型不允许。
        /// </summary>
        private static readonly HashSet<Type> builtInParserTypes = new HashSet<Type>(parsers.Keys);

        /// <summary>
        /// 添加自定义类型解析器，有内置解析器的类型（如 <see cref="DateTime"/>）允许覆盖注册，其余已实现 <see cref="IConvertible"/> 的类型不允许。
        /// <para>解析函数第二参数为调用方指定的解析格式，不支持或该次转换未指定时为 null，可自行忽略。</para>
        /// </summary>
        /// <param name="type">目标类型。</param>
        /// <param name="parser">解析函数。</param>
        /// <exception cref="ArgumentException"><paramref name="type"/> 实现了 <see cref="IConvertible"/> 且无内置解析器时抛出。</exception>
        public static void AddParser(Type type, Func<object, string, object> parser)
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
        /// <exception cref="InvalidCastException">null 或 DBNull 与目标类型不同轨时抛出（DBNull 与 null 同轨，引用类型与可空类型返回 null，非可空值类型抛出）。</exception>
        public static T ChangeType<T>(object value)
        {
            return (T)ChangeTypeCore(value, typeof(T), CultureInfo.InvariantCulture, null);
        }

        /// <summary>
        /// 将数据库值转换为指定类型，使用指定的格式提供程序。
        /// <para>注意：小数转整数等有损转换不做拦截（如 3.7 → 4），转换是否合理由调用方保证。</para>
        /// </summary>
        /// <typeparam name="T">目标类型。</typeparam>
        /// <param name="value">要转换的值。</param>
        /// <param name="provider">格式提供程序。</param>
        /// <exception cref="InvalidCastException">无法转换时抛出。</exception>
        public static T ChangeType<T>(object value, IFormatProvider provider)
        {
            return (T)ChangeTypeCore(value, typeof(T), provider, null);
        }

        /// <summary>
        /// 将数据库值按指定格式解析为 <see cref="DateTime"/>，格式解析以不变文化为默认格式提供程序。
        /// </summary>
        /// <param name="value">要转换的值。</param>
        /// <param name="format">解析格式字符串。</param>
        /// <param name="provider">格式提供程序。</param>
        public static DateTime? ToDateTime(object value, string format, IFormatProvider provider = null)
        {
            Guard.ThrowIfNullOrWhiteSpace(format, nameof(format));
            return (DateTime?)ChangeTypeCore(value, typeof(DateTime?), provider, format);
        }

        /// <summary>
        /// 将数据库值按指定格式解析为 <see cref="DateTimeOffset"/>，格式解析以不变文化为默认格式提供程序。
        /// </summary>
        /// <param name="value">要转换的值。</param>
        /// <param name="format">解析格式字符串。</param>
        /// <param name="provider">格式提供程序。</param>
        public static DateTimeOffset? ToDateTimeOffset(object value, string format, IFormatProvider provider = null)
        {
            Guard.ThrowIfNullOrWhiteSpace(format, nameof(format));
            return (DateTimeOffset?)ChangeTypeCore(value, typeof(DateTimeOffset?), provider, format);
        }

        /// <summary>
        /// 将数据库值按指定格式解析为 <see cref="TimeSpan"/>，格式解析以不变文化为默认格式提供程序。
        /// </summary>
        /// <param name="value">要转换的值。</param>
        /// <param name="format">解析格式字符串。</param>
        /// <param name="provider">格式提供程序。</param>
        public static TimeSpan? ToTimeSpan(object value, string format, IFormatProvider provider = null)
        {
            Guard.ThrowIfNullOrWhiteSpace(format, nameof(format));
            return (TimeSpan?)ChangeTypeCore(value, typeof(TimeSpan?), provider, format);
        }

        /// <summary>
        /// 将数据库值转换为指定类型，使用不变文化 <see cref="CultureInfo.InvariantCulture"/> 作为格式提供程序。
        /// <para>注意：小数转整数等有损转换不做拦截（如 3.7 → 4），转换是否合理由调用方保证。</para>
        /// </summary>
        /// <param name="value">要转换的值。</param>
        /// <param name="targetType">目标类型。</param>
        /// <exception cref="InvalidCastException">无法转换时抛出。</exception>
        public static object ChangeType(object value, Type targetType)
        {
            return ChangeTypeCore(value, targetType, CultureInfo.InvariantCulture, null);
        }

        /// <summary>
        /// 将数据库值转换为指定类型，使用指定的格式提供程序。
        /// <para>注意：小数转整数等有损转换不做拦截（如 3.7 → 4），转换是否合理由调用方保证。</para>
        /// </summary>
        /// <param name="value">要转换的值。</param>
        /// <param name="targetType">目标类型。</param>
        /// <param name="provider">格式提供程序。</param>
        /// <exception cref="InvalidCastException">无法转换时抛出。</exception>
        public static object ChangeType(object value, Type targetType, IFormatProvider provider)
        {
            return ChangeTypeCore(value, targetType, provider, null);
        }

        /// <summary>
        /// 全部公共转换重载的统一管线，直通与 DBNull 同轨检查后按枚举、解析器、TypeConverter 与标准 Convert 四层顺序转换，
        /// format 经解析器协议传导为解析函数第二参数。
        /// <para>format 仅由强类型时间类方法传入且已校验非空白，不支持或未指定的解析器收到 null；缺省格式提供程序为不变文化。</para>
        /// </summary>
        /// <param name="value">要转换的值。</param>
        /// <param name="targetType">目标类型。</param>
        /// <param name="provider">格式提供程序。</param>
        /// <param name="format">解析格式字符串，null 视同未指定。</param>
        private static object ChangeTypeCore(object value, Type targetType, IFormatProvider provider, string format)
        {
            Guard.ThrowIfNull(targetType, nameof(targetType));

            // 目标类型为 object 时原样返回
            if (targetType == typeof(object))
                return value;

            // 处理可空类型
            Type underlyingType = Nullable.GetUnderlyingType(targetType);
            Type conversionType = underlyingType ?? targetType;
            bool isNullable = underlyingType != null;

            // null 与 DBNull 同轨（SQL null 的两个载体），引用类型与可空类型返回 null，非可空值类型抛出；
            // string 不再特判，与其他引用类型一致由本分支处理，format 不参与 null 判定
            if (value == null || value is DBNull)
            {
                if (conversionType == typeof(DBNull))
                    return DBNull.Value;

                if (!conversionType.IsValueType || isNullable)
                    return null;

                throw new InvalidCastException($"无法将 null 或 DBNull 转换为类型 '{targetType}'。");
            }

            // 值已是目标类型时原样返回，format 不参与
            if (value.GetType() == conversionType)
                return value;

            // 空字符串对可空类型视为 null，非可空类型继续走正常转换（可能抛出异常）
            if (isNullable && value is string str && string.IsNullOrEmpty(str))
                return null;

            // 1. 枚举类型
            if (conversionType.IsEnum)
                return Enum.Parse(conversionType, value.ToString(), true);

            // 2. 内置解析器，format 作为第二参数传导，解析器不支持或未指定时为 null
            if (parsers.TryGetValue(conversionType, out var parser))
                return parser(value, format);

            // 3. TypeConverter
            var converter = TypeDescriptor.GetConverter(conversionType);
            if (converter != null && converter.CanConvertFrom(value.GetType()))
                return converter.ConvertFrom(value);

            // 4. 标准 Convert.ChangeType
            return Convert.ChangeType(value, conversionType, provider);
        }
    }
}
