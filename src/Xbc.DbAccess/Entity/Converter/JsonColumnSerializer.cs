using System.Text.Json;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// JSON 列的序列化实现，写路径按属性声明类型将属性值序列化为 JSON 文本，读路径按属性类型将 JSON 文本反序列化为属性值。
    /// <para>序列化选项为 System.Text.Json 默认设置（PascalCase 属性名、不缩进），两侧均按同一声明类型执行保证往返对称。</para>
    /// </summary>
    internal static class JsonColumnSerializer
    {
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
            return JsonSerializer.Deserialize(json, declaredType);
        }
    }
}
