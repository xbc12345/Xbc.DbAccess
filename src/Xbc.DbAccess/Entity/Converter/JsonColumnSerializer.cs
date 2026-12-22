using System.Text.Json;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// JSON 列的序列化实现，按属性声明类型在属性值与 JSON 文本间双向转换。
    /// <para>写入为 System.Text.Json 默认设置（PascalCase 属性名、不缩进）；读取对属性名大小写不敏感，兼容外部系统按 camelCase 等惯例写入的文本。</para>
    /// </summary>
    internal static class JsonColumnSerializer
    {
        /// <summary>
        /// 反序列化选项：属性名大小写不敏感，写路径仍为默认设置（PascalCase），同一声明类型往返对称。
        /// </summary>
        private static readonly JsonSerializerOptions DeserializeOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        /// <summary>
        /// 将属性值序列化为 JSON 文本。
        /// </summary>
        /// <param name="value">属性值，不为 null（null 由调用方先行处理为 DBNull）。</param>
        /// <param name="declaredType">属性声明类型。</param>
        public static string Serialize(object value, Type declaredType)
        {
            return JsonSerializer.Serialize(value, declaredType);
        }

        /// <summary>
        /// 将 JSON 文本反序列化为属性值。
        /// </summary>
        /// <param name="json">JSON 文本。</param>
        /// <param name="declaredType">属性声明类型。</param>
        public static object Deserialize(string json, Type declaredType)
        {
            return JsonSerializer.Deserialize(json, declaredType, DeserializeOptions);
        }
    }
}
