using System.Data;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 为 <see cref="DataRow"/> 提供按列名获取强类型值的扩展方法，值转换统一走 <see cref="DbValueConvert"/> 引擎。
    /// <para>DataRow 没有原生按名强类型 API，取值一律经引擎转为强类型，与 <see cref="DbDataReaderExtensions"/> 的提供程序原生强类型读取是两套语义。</para>
    /// </summary>
    public static class DataRowExtensions
    {
        /// <summary>
        /// 获取指定列的值并转为 <see cref="string"/> 类型。
        /// </summary>
        public static string GetString(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<string>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="bool"/> 类型。
        /// </summary>
        public static bool? GetBoolean(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<bool?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="byte"/> 类型。
        /// </summary>
        public static byte? GetByte(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<byte?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="short"/> 类型。
        /// </summary>
        public static short? GetInt16(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<short?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="int"/> 类型。
        /// </summary>
        public static int? GetInt32(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<int?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="long"/> 类型。
        /// </summary>
        public static long? GetInt64(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<long?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="float"/> 类型。
        /// </summary>
        public static float? GetFloat(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<float?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="double"/> 类型。
        /// </summary>
        public static double? GetDouble(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<double?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="decimal"/> 类型。
        /// </summary>
        public static decimal? GetDecimal(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<decimal?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="Guid"/> 类型，byte[]（16 字节）来源（如 Oracle RAW(16)）由引擎解析器支持。
        /// </summary>
        public static Guid? GetGuid(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<Guid?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="DateTime"/> 类型，DateTimeOffset 来源取其 UTC 时间（与引擎解析器一致）。
        /// </summary>
        public static DateTime? GetDateTime(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<DateTime?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并使用指定格式转为 <see cref="DateTime"/> 类型。
        /// </summary>
        public static DateTime? GetDateTime(this DataRow row, string columnName, string format, IFormatProvider formatProvider = null)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ToDateTime(row[columnName], format, formatProvider);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="DateTimeOffset"/> 类型，DateTime 来源保留其 Kind（与引擎解析器一致）。
        /// </summary>
        public static DateTimeOffset? GetDateTimeOffset(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<DateTimeOffset?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并使用指定格式转为 <see cref="DateTimeOffset"/> 类型。
        /// </summary>
        public static DateTimeOffset? GetDateTimeOffset(this DataRow row, string columnName, string format, IFormatProvider formatProvider = null)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ToDateTimeOffset(row[columnName], format, formatProvider);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="TimeSpan"/> 类型。
        /// </summary>
        public static TimeSpan? GetTimeSpan(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ChangeType<TimeSpan?>(row[columnName]);
        }

        /// <summary>
        /// 获取指定列的值并使用指定格式转为 <see cref="TimeSpan"/> 类型。
        /// </summary>
        public static TimeSpan? GetTimeSpan(this DataRow row, string columnName, string format, IFormatProvider formatProvider = null)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            return DbValueConvert.ToTimeSpan(row[columnName], format, formatProvider);
        }

        /// <summary>
        /// 获取指定列的值并转为指定类型。
        /// </summary>
        public static T GetFieldValue<T>(this DataRow row, string columnName)
        {
            Guard.ThrowIfNull(row, nameof(row));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            // 与同文件其他 GetXxx、NamedDbParameterCollection.GetValue、ExecuteScalarAsync 的转换语义一致，统一走引擎
            return (T)DbValueConvert.ChangeType(row[columnName], typeof(T));
        }
    }
}
