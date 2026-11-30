using System.Globalization;
using System.Text;

namespace Xbc.DbAccess.Common
{
    /// <summary>
    /// 参数名清理器，将列名、字典键等基名转换为各提供程序公认的合法参数名基名。
    /// <para>注意：极端情况下不同基名清理后可能相同，一方的非法字符转义结果恰好与另一方的字面命名吻合
    /// （如 "My Col" 转义出的 "Myu0020Col" 与字面命名的 "Myu0020Col"），此时构建命令会因参数重名而失败。</para>
    /// </summary>
    internal static class ParameterNameSanitizer
    {
        /// <summary>
        /// 生成合法的参数名基名，非法字符替换为 Unicode 码点转义（如中文 U+540D → u540d），
        /// 首字符不是 ASCII 字母时补 p_ 前缀（如 "1Price" → "p_1Price"）。
        /// </summary>
        /// <param name="baseName">参数名基名（通常是列名或字典键）。</param>
        /// <returns>清理后的参数名基名，空基名返回 "p_"。</returns>
        public static string CreateSafeName(string baseName)
        {
            if (string.IsNullOrEmpty(baseName))
                return "p_";

            var sb = new StringBuilder(baseName.Length + 2);
            foreach (var c in baseName)
            {
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_')
                {
                    // ASCII 字母、数字、下划线是各提供程序公认的参数名字符，原样保留
                    sb.Append(c);
                }
                else
                {
                    // 其余字符转义为 u + 4 位十六进制码点（「名」→ u540d），结果必为 ASCII 且互不相同
                    sb.Append('u').Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                }
            }

            // 转义结果以 u 开头天然合法；数字或下划线开头的基名原样保留，需补前缀
            var firstChar = sb[0];
            if (!(firstChar >= 'a' && firstChar <= 'z') && !(firstChar >= 'A' && firstChar <= 'Z'))
                sb.Insert(0, "p_");

            return sb.ToString();
        }
    }
}
