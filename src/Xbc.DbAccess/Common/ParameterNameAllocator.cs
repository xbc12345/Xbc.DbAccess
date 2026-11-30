using System.Data.Common;

namespace Xbc.DbAccess.Common
{
    /// <summary>
    /// 参数名分配器（不带方言前缀），将基名清理后分配唯一参数名，重名时自动追加 _2、_3 等数字后缀。
    /// <para>基名统一经 <see cref="ParameterNameSanitizer.CreateSafeName"/> 清理，调用方无需预先处理。
    /// 同一条 SQL 的参数应共用同一实例，避免组合名与真实列名生成的参数重名。</para>
    /// </summary>
    internal sealed class ParameterNameAllocator
    {
        private readonly HashSet<string> usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 初始化分配器，可登记一批已占用的参数名，之后的分配会避开它们。
        /// </summary>
        /// <param name="reservedNames">已占用的参数名，null 或空集合表示无。</param>
        public ParameterNameAllocator(IEnumerable<string> reservedNames = null)
        {
            if (reservedNames == null)
                return;

            foreach (var name in reservedNames)
            {
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                usedNames.Add(ParameterNameSanitizer.CreateSafeName(name));
            }
        }

        /// <summary>
        /// 初始化分配器，登记已有参数占用的名称，之后的分配会避开它们。
        /// <para>已有参数名先剥去方言前缀（<c>@Age</c> → <c>Age</c>）再登记，与 <see cref="Allocate(string)"/> 生成的裸名比较；
        /// 若直接登记全名 <c>@Age</c>，生成的裸名 <c>Age</c> 与其永不相等，避让不会生效。</para>
        /// </summary>
        /// <param name="reservedParameters">已有参数集合，null 表示无，无名参数跳过。</param>
        /// <param name="parameterPrefix">方言参数前缀（IDbParameterBuilder.ParameterPrefix）。</param>
        public ParameterNameAllocator(IEnumerable<DbParameter> reservedParameters, string parameterPrefix)
        {
            Guard.ThrowIfNullOrWhiteSpace(parameterPrefix, nameof(parameterPrefix));

            if (reservedParameters == null)
                return;

            foreach (var parameter in reservedParameters)
            {
                var name = parameter?.ParameterName;
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                // 用 StartsWith 精确剥一次前缀而非 TrimStart，参数名可能本就不带前缀，@@X 这类重复前缀也不会误剥。
                // 裸名原样登记、不再清理，Allocate 的比较基于原始裸名，若先清理（如 1Price → p_1Price）反而会多占一个名字
                var bareName = name.StartsWith(parameterPrefix, StringComparison.Ordinal)
                    ? name.Substring(parameterPrefix.Length)
                    : name;

                usedNames.Add(bareName);
            }
        }

        /// <summary>
        /// 分配唯一参数名。
        /// </summary>
        /// <param name="baseName">基名（列名或组合名），内部经 <see cref="ParameterNameSanitizer.CreateSafeName"/> 清理。</param>
        /// <returns>未被占用时返回清理后的基名，否则返回追加了数字后缀的名称。</returns>
        public string Allocate(string baseName)
        {
            // 清理集中在分配器内完成，调用方无需关心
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
        /// 分配带序号后缀的唯一参数名（<c>基名_序号</c>，如 <c>CustomerId_0</c>）。
        /// <para>批次写入与 IN 集合展开按序号命名，满批次时各批次 SQL 文本完全相同，利于数据库缓存执行计划；
        /// 与已有名冲突时照常追加后缀避让。</para>
        /// </summary>
        /// <param name="baseName">基名（列名或参数名），内部经 <see cref="ParameterNameSanitizer.CreateSafeName"/> 清理。</param>
        /// <param name="index">序号（批次内行号或集合元素下标）。</param>
        /// <returns>未被占用时返回清理后的组合名，否则返回追加了数字后缀的名称。</returns>
        public string Allocate(string baseName, int index)
        {
            return Allocate($"{baseName}_{index}");
        }

        /// <summary>
        /// 登记一个已占用的参数名，之后的分配会避开它。
        /// </summary>
        /// <param name="name">已占用的参数名，内部同样经清理。</param>
        public void Reserve(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return;

            usedNames.Add(ParameterNameSanitizer.CreateSafeName(name));
        }
    }
}
