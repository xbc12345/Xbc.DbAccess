namespace Xbc.DbAccess.Common
{
    /// <summary>
    /// SQL 标识符工具，提供标识符字符判定（关键词检测、参数占位符匹配等场景共用的词边界约定）
    /// 与唯一短标识符生成（如 q_1a2b3c4d，用作子查询别名、保存点名称，避免与语句已有标识符重名）。
    /// </summary>
    internal static class SqlIdentifierHelper
    {
        /// <summary>
        /// 是否为 SQL 标识符字符（Unicode 字母、数字、下划线）。
        /// <para>按 Unicode 字母而非 ASCII 判定，标识符可能由中文等书写（如参数名 @名称），按 ASCII 会误断词边界。</para>
        /// </summary>
        /// <param name="c">待判定字符。</param>
        /// <returns>是标识符字符时返回 true。</returns>
        public static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        /// <summary>
        /// 生成带前缀的唯一短标识符，随机段默认仅取 8 位十六进制，以适配部分数据库的标识符长度限制。
        /// </summary>
        /// <param name="prefix">标识符前缀。</param>
        /// <param name="length">随机段长度。默认 8 位，最大 16 位。</param>
        /// <returns>格式为“前缀_随机段”的短标识符。</returns>
        public static string Generate(string prefix, int length = 8)
        {
            if (length > 16)
                length = 16;

            return $"{prefix}_{Guid.NewGuid().ToString("N").Substring(0, length)}";
        }
    }
}
