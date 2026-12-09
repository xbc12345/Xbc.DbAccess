namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 映射委托缓存的全局治理策略（建议启动期设置一次，运行期热改仅作启发式生效）。
    /// <para>清理在插入期惰性触发，也可显式调用 <see cref="Sweep"/>；命中即续期，热条目不会被清理。</para>
    /// <para>注意：上限为软上限；扫描与插入间无原子性，并发插入可使瞬时条目数略超上限。</para>
    /// </summary>
    public static class EntityMapperCachePolicy
    {
        /// <summary>
        /// 缓存最大条目数；null 表示无上限（默认）。
        /// <para>超出时在插入期按最后访问时间移除最旧条目；常规应用推荐 1000。</para>
        /// </summary>
        public static int? MaxEntries { get; set; }

        /// <summary>
        /// 缓存条目空闲过期时长（自最后访问起算）；null 表示不过期（默认）。
        /// <para>过期条目在插入期扫描或显式 <see cref="Sweep"/> 时移除；常规应用推荐 2 小时。</para>
        /// </summary>
        public static TimeSpan? IdleExpiration { get; set; }

        /// <summary>
        /// 按当前策略立即清扫映射缓存，先移除空闲超期条目，再按最后访问时间移除最旧条目直至 <see cref="MaxEntries"/> 上限内。
        /// <para>供宿主（如 ASP.NET 的 HostedService）后台定时调用，覆盖无查询流量时的回收；有查询流量时插入期已自动触发，无需手动调用。</para>
        /// </summary>
        public static void Sweep()
        {
            EntityMapperCache.SweepCaches();
        }
    }
}
