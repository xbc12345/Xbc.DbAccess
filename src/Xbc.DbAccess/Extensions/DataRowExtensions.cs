using System.Data;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 为 <see cref="DataRow"/> 提供按列名获取值的扩展方法。
    /// <para>值转换统一走 <see cref="DbValueConvert"/> 引擎（不变文化、DBNull 与 null 同轨、内置解析器），
    /// 与 <see cref="DbDataReaderExtensions"/> 的提供程序原生强类型读取是两套语义，差异源于
    /// DataRow 没有原生按名强类型 API，取值必须经转换完成。</para>
    /// </summary>
    public static class DataRowExtensions
    {
        /// <summary>
        /// 获取指定列的值并转为 <see cref="string"/> 类型。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        public static string GetString(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<string>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="bool"/> 类型。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        public static bool? GetBoolean(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<bool?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="byte"/> 类型。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        public static byte? GetByte(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<byte?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="short"/> 类型。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        public static short? GetInt16(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<short?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="int"/> 类型。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        public static int? GetInt32(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<int?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="long"/> 类型。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        public static long? GetInt64(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<long?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="float"/> 类型。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        public static float? GetFloat(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<float?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="double"/> 类型。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        public static double? GetDouble(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<double?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="decimal"/> 类型。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        public static decimal? GetDecimal(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<decimal?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="Guid"/> 类型，byte[]（16 字节）来源（如 Oracle RAW(16)）由引擎解析器支持。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        public static Guid? GetGuid(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<Guid?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="DateTime"/> 类型，DateTimeOffset 来源取其 UTC 时间（与引擎解析器一致）。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        public static DateTime? GetDateTime(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<DateTime?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并使用指定格式转为 <see cref="DateTime"/> 类型。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        /// <param name="format">日期时间格式字符串，经引擎校验非空白。</param>
        /// <param name="formatProvider">格式提供程序。</param>
        public static DateTime? GetDateTime(this DataRow row, string columnName, string format, IFormatProvider formatProvider = null)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ToDateTime(row[columnName], format, formatProvider);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="DateTimeOffset"/> 类型，DateTime 来源保留其 Kind（与引擎解析器一致）。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        public static DateTimeOffset? GetDateTimeOffset(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<DateTimeOffset?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并使用指定格式转为 <see cref="DateTimeOffset"/> 类型。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        /// <param name="format">日期时间偏移格式字符串，经引擎校验非空白。</param>
        /// <param name="formatProvider">格式提供程序。</param>
        public static DateTimeOffset? GetDateTimeOffset(this DataRow row, string columnName, string format, IFormatProvider formatProvider = null)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ToDateTimeOffset(row[columnName], format, formatProvider);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="TimeSpan"/> 类型。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        public static TimeSpan? GetTimeSpan(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<TimeSpan?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并使用指定格式转为 <see cref="TimeSpan"/> 类型。
        /// </summary>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        /// <param name="format">时间跨度格式字符串，经引擎校验非空白。</param>
        /// <param name="formatProvider">格式提供程序。</param>
        public static TimeSpan? GetTimeSpan(this DataRow row, string columnName, string format, IFormatProvider formatProvider = null)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ToTimeSpan(row[columnName], format, formatProvider);
        }

        /// <summary>
        /// 获取指定列的值并转为指定类型。
        /// </summary>
        /// <typeparam name="T">值的类型。</typeparam>
        /// <param name="row">数据行。</param>
        /// <param name="columnName">列名。</param>
        /// <exception cref="InvalidCastException">列值为 DBNull 且目标类型不可接受 null（非可空值类型或非 string 引用类型）时抛出。</exception>
        public static T GetFieldValue<T>(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            // 与同文件其他 GetXxx、DbParameterCollection.GetValue、ExecuteScalarAsync 的转换语义一致，统一走引擎
            return (T)DbValueConvert.ChangeType(row[columnName], typeof(T));
        }
    }
}
