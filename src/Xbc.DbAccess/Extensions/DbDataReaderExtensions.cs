using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 为 <see cref="DbDataReader"/> 提供按列名获取值的扩展方法。
    /// <para>强类型 GetXxx 与 GetFieldValue 走提供程序原生读取，列类型不符即抛、不做宽松转换，
    /// 目标类型支持驱动专属类型（如 SqlBytes）；与 <see cref="DataRowExtensions"/> 的引擎宽松转换是两套语义，
    /// 差异源于 reader 有原生按序号强类型 API 而 DataRow 没有，两侧按各载体的本质取用。</para>
    /// </summary>
    public static class DbDataReaderExtensions
    {
        /// <summary>
        /// 检查指定列的值是否为 <see cref="DBNull.Value"/>。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="columnName">列名。</param>
        public static bool IsDBNull(this DbDataReader reader, string columnName)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            var ordinal = reader.GetOrdinal(columnName);
            return reader.IsDBNull(ordinal);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="string"/> 类型。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="columnName">列名。</param>
        public static string GetString(this DbDataReader reader, string columnName)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            var ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
                return null;

            return reader.GetString(ordinal);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="bool"/> 类型。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="columnName">列名。</param>
        public static bool? GetBoolean(this DbDataReader reader, string columnName)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            var ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
                return null;

            return reader.GetBoolean(ordinal);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="byte"/> 类型。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="columnName">列名。</param>
        public static byte? GetByte(this DbDataReader reader, string columnName)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            var ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
                return null;

            return reader.GetByte(ordinal);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="short"/> 类型。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="columnName">列名。</param>
        public static short? GetInt16(this DbDataReader reader, string columnName)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            var ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
                return null;

            return reader.GetInt16(ordinal);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="int"/> 类型。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="columnName">列名。</param>
        public static int? GetInt32(this DbDataReader reader, string columnName)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            var ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
                return null;

            return reader.GetInt32(ordinal);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="long"/> 类型。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="columnName">列名。</param>
        public static long? GetInt64(this DbDataReader reader, string columnName)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            var ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
                return null;

            return reader.GetInt64(ordinal);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="float"/> 类型。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="columnName">列名。</param>
        public static float? GetFloat(this DbDataReader reader, string columnName)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            var ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
                return null;

            return reader.GetFloat(ordinal);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="double"/> 类型。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="columnName">列名。</param>
        public static double? GetDouble(this DbDataReader reader, string columnName)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            var ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
                return null;

            return reader.GetDouble(ordinal);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="decimal"/> 类型。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="columnName">列名。</param>
        public static decimal? GetDecimal(this DbDataReader reader, string columnName)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            var ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
                return null;

            return reader.GetDecimal(ordinal);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="Guid"/> 类型。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="columnName">列名。</param>
        public static Guid? GetGuid(this DbDataReader reader, string columnName)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            var ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
                return null;

            return reader.GetGuid(ordinal);
        }

        /// <summary>
        /// 获取指定列的值并转为 <see cref="DateTime"/> 类型。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="columnName">列名。</param>
        public static DateTime? GetDateTime(this DbDataReader reader, string columnName)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            var ordinal = reader.GetOrdinal(columnName);
            if (reader.IsDBNull(ordinal))
                return null;

            return reader.GetDateTime(ordinal);
        }

        /// <summary>
        /// 获取指定列的值并转为指定类型。
        /// <para>经提供程序原生 <c>GetFieldValue</c> 读取，目标类型支持驱动专属类型，不经过 <see cref="DbValueConvert"/> 引擎。</para>
        /// <para>DBNull 语义与 <see cref="GetString"/> 等同族方法一致，可空与引用类型返回 null，非可空值类型抛异常；
        /// object 目标为透传形态，DBNull 原样返回，与引擎的 object 直通分支一致。</para>
        /// </summary>
        /// <typeparam name="T">值的类型。</typeparam>
        /// <param name="reader">数据读取器。</param>
        /// <param name="columnName">列名。</param>
        public static T GetFieldValue<T>(this DbDataReader reader, string columnName)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            var targetType = typeof(T);
            var ordinal = reader.GetOrdinal(columnName);

            // object 目标为透传形态，与引擎的 object 直通分支一致，DBNull 原样返回而非转 null
            if (targetType == typeof(object))
                return (T)reader.GetValue(ordinal);

            if (reader.IsDBNull(ordinal))
            {
                if (Nullable.GetUnderlyingType(targetType) != null || !targetType.IsValueType)
                    return default;

                throw new InvalidCastException($"无法将列 '{columnName}' 的 DBNull 转换为类型 '{targetType}'。");
            }

            return reader.GetFieldValue<T>(ordinal);
        }

        /// <summary>
        /// 获取指定列的值。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="columnName">列名。</param>
        public static object GetValue(this DbDataReader reader, string columnName)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));

            var ordinal = reader.GetOrdinal(columnName);
            return reader.GetValue(ordinal);
        }
    }
}
