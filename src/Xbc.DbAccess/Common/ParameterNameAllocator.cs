using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 参数名分配器（不带方言前缀），同一条 SQL 的参数应共用同一实例，避免组合名与真实列名生成的参数重名。
    /// <para>基名统一经 <see cref="ParameterNameSanitizer.CreateSafeName"/> 清理后分配唯一参数名，重名时自动追加 _2、_3 等数字后缀，调用方无需预先处理。</para>
    /// </summary>
    internal sealed class ParameterNameAllocator
    {
        private readonly HashSet<string> usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 初始化分配器，可登记一批已占用的参数名，之后的分配会避开它们。
        /// </summary>
        /// <param name="reservedNames">已占用的参数名。</param>
        public ParameterNameAllocator(IEnumerable<string> reservedNames = null)
        {
            if (reservedNames != null)
            {
                foreach (var name in reservedNames)
                {
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    usedNames.Add(ParameterNameSanitizer.CreateSafeName(name));
                }
            }
        }

        /// <summary>
        /// 初始化分配器，登记已有参数占用的名称，先剥去方言前缀（<c>@Age</c> → <c>Age</c>），之后的分配会避开它们。
        /// </summary>
        /// <param name="reservedParameters">已有参数集合。</param>
        /// <param name="parameterPrefix">方言参数前缀。</param>
        public ParameterNameAllocator(IEnumerable<DbParameter> reservedParameters, string parameterPrefix)
        {
            if (reservedParameters == null)
                return;

            foreach (var parameter in reservedParameters)
            {
                var name = parameter?.ParameterName;
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                var bareName = name.StartsWith(parameterPrefix, StringComparison.Ordinal)
                    ? name.Substring(parameterPrefix.Length)
                    : name;

                usedNames.Add(bareName);
            }
        }

        /// <summary>
        /// 分配唯一参数名。
        /// </summary>
        /// <param name="baseName">基名。</param>
        public string Allocate(string baseName)
        {
            baseName = ParameterNameSanitizer.CreateSafeName(baseName);
            if (usedNames.Add(baseName))
                return baseName;

            for (int suffix = 2; ; suffix++)
            {
                var candidate = $"{baseName}_{suffix}";
                if (usedNames.Add(candidate))
                    return candidate;
            }
        }

        /// <summary>
        /// 分配带序号后缀的唯一参数名（格式为<c>基名_序号</c>，如 <c>CustomerId_0</c>）。
        /// </summary>
        /// <param name="baseName">基名。</param>
        /// <param name="index">序号（批次内行号或集合元素下标）。</param>
        public string Allocate(string baseName, int index)
        {
            return Allocate($"{baseName}_{index}");
        }
    }
}
