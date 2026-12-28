namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 映射委托缓存的全局治理策略，建议启动期设置一次，运行期热改仅作启发式生效。
    /// </summary>
    public static class EntityMapperCachePolicy
    {
        /// <summary>
        /// 缓存最大条目数，null 表示无上限（默认）；超限按最后访问时间移除最旧条目（软上限，并发插入可瞬时略超）。
        /// </summary>
        public static int? MaxEntries { get; set; }

        /// <summary>
        /// 缓存条目空闲过期时长（自最后访问起算），null 表示不过期（默认）。
        /// </summary>
        public static TimeSpan? IdleExpiration { get; set; }

        /// <summary>
        /// 按当前策略立即清扫映射缓存。
        /// </summary>
        public static void Sweep()
        {
            EntityMapperCache.SweepCaches();
        }
    }
}
