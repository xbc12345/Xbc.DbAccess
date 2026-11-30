namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 文本到文本转换器便捷基类（string 属性 → 文本存储域，如加密文本、编码、脱敏），统一承载 null 与空串的双向守卫。
    /// <para>本基类为可选的便捷实现方式（框架不强制继承）：string 属性的转换器也可直接实现
    /// <see cref="IDbValueConverter{String}"/> 或按方法签名匹配的自由形态。</para>
    /// <para>建议文本到文本转换器继承本基类，由基类统一空串与 null 的守卫语义（自由实现的读向/写向不对称会破坏空串语义与判空谓词的行为一致性）。</para>
    /// <para>守卫语义（读向/写向对称，保证往返一致）：</para>
    /// <list type="bullet">
    /// <item>null → null：写路径由框架映射为 <see cref="DBNull"/>，读路径数据库 NULL 映射回 null，转换器不参与 null 域。</item>
    /// <item>"" → ""：空串恒空串。判空谓词（IsNullOrEmpty/IsNullOrWhiteSpace）与空串内联规则依赖该稳定性，
    /// 自由实现把 "" 变换为其他文本（或反向）会破坏空串语义的一致性。</item>
    /// <item>非空输入的 null 产物放行：转换核心可返回 null 表达哨兵语义（如 "N/A" → null）。</item>
    /// </list>
    /// <para>实现方仅实现两个转换核心（读/写可为不同变换，如加密/解密）；不得以同签名公共方法隐藏基类的
    /// <c>ConvertTo</c>/<c>ConvertFrom</c>（会绕过守卫）。</para>
    /// </summary>
    public abstract class StringValueConverter : IDbValueConverter<string>
    {
        /// <summary>
        /// 将属性文本转换为存储文本（写入时）。null 与空串由基类守卫处理，不会到达本方法。
        /// </summary>
        /// <param name="value">属性侧的非空文本。</param>
        /// <returns>存储侧文本；null 表示哨兵语义（该值存储为 NULL）。</returns>
        protected abstract string ConvertToCore(string value);

        /// <summary>
        /// 将存储文本转换为属性文本（读取时）。NULL 与空串由基类守卫处理，不会到达本方法。
        /// </summary>
        /// <param name="value">存储侧的非空文本。</param>
        /// <returns>属性侧文本；null 表示哨兵语义。</returns>
        protected abstract string ConvertFromCore(string value);

        /// <summary>
        /// 属性文本转换为存储文本（写入时）：null 走 DBNull 通道、空串恒空串，其余交由 <see cref="ConvertToCore"/> 变换。
        /// </summary>
        /// <param name="value">属性文本。</param>
        /// <returns>存储文本。</returns>
        public object ConvertTo(string value)
        {
            if (value == null)
                return null;

            if (value.Length == 0)
                return value;

            return ConvertToCore(value);
        }

        /// <summary>
        /// 存储文本转换为属性文本（读取时）：<see cref="DBNull"/>/null 映射为 null、空串恒空串，其余交由 <see cref="ConvertFromCore"/> 变换。
        /// </summary>
        /// <param name="dbValue">存储文本。</param>
        /// <returns>属性文本。</returns>
        public string ConvertFrom(object dbValue)
        {
            if (dbValue == null || dbValue is DBNull)
                return null;

            if (dbValue is "")
                return "";

            return ConvertFromCore((string)dbValue);
        }
    }
}
