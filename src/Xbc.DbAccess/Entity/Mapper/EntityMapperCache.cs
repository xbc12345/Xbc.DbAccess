using System.Collections.Concurrent;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 实体映射与投影映射共用的映射委托缓存。
    /// </summary>
    internal static class EntityMapperCache
    {
        /// <summary>
        /// 缓存条目，编译后的委托 + 最后访问时间戳。
        /// </summary>
        private sealed class CacheEntry
        {
            public readonly Lazy<Delegate> Mapper;// 编译后的映射委托
            public long LastAccessTicks;// 最后访问时间戳，经 Volatile 读写防 32 位进程下 long 撕裂

            public CacheEntry(Lazy<Delegate> value)
            {
                Mapper = value;
                LastAccessTicks = StopwatchClock.ElapsedTicks;
            }
        }
        /// <summary>
        /// 实体映射委托缓存，键为（实体类型, 架构哈希）组合键。
        /// <para>同一实体类型在不同查询的结果集下列序与类型可能不同，按架构哈希区分；
        /// 非泛型入口（导航装配、多结果集）经委托协变强转为 <see cref="Func{DbDataReader, Object}"/> 复用同一委托。</para>
        /// </summary>
        private static readonly ConcurrentDictionary<(Type EntityType, long SchemaHash), CacheEntry> MapperCache
            = new ConcurrentDictionary<(Type EntityType, long SchemaHash), CacheEntry>();

        /// <summary>
        /// 投影映射委托缓存，键为 <see cref="ProjectionMapperKey"/> 组合键。
        /// </summary>
        private static readonly ConcurrentDictionary<ProjectionMapperKey, CacheEntry> ProjectionMapperCache
            = new ConcurrentDictionary<ProjectionMapperKey, CacheEntry>();

        /// <summary>
        /// 获取或添加实体映射委托。
        /// </summary>
        internal static Delegate GetOrAddEntityMapper((Type EntityType, long SchemaHash) key, Func<Delegate> createMapper)
        {
            return GetOrAdd(MapperCache, key, createMapper);
        }

        /// <summary>
        /// 获取或添加投影映射委托。
        /// </summary>
        internal static Delegate GetOrAddProjectionMapper(ProjectionMapperKey key, Func<Delegate> createMapper)
        {
            return GetOrAdd(ProjectionMapperCache, key, createMapper);
        }

        /// <summary>通用取用算法（命中即续期 / miss 懒编译 / 插入期清扫）。</summary>
        private static Delegate GetOrAdd<TKey>(ConcurrentDictionary<TKey, CacheEntry> cache, TKey key, Func<Delegate> createMapper)
        {
            // TryGetValue 命中路径零闭包分配，命中即续期（清理永远不动刚续期的热条目），续期后直接返回，清扫仅由插入路径触发
            if (cache.TryGetValue(key, out var entry))
            {
                Volatile.Write(ref entry.LastAccessTicks, StopwatchClock.ElapsedTicks);
                return entry.Mapper.Value;
            }

            // miss：插入并编译，ExecutionAndPublication 保证并发下单键单次编译
            var lazy = new Lazy<Delegate>(createMapper, LazyThreadSafetyMode.ExecutionAndPublication);
            entry = cache.GetOrAdd(key, new CacheEntry(lazy));

            // 插入期清扫（miss = 编译新委托的低频时刻），策略未设置（默认）时跳过，行为与无治理完全一致
            if (EntityMapperCachePolicy.MaxEntries.HasValue || EntityMapperCachePolicy.IdleExpiration.HasValue)
                SweepCache(cache);

            return entry.Mapper.Value;
        }

        /// <summary>
        /// 单缓存清扫，先移除空闲超期条目，仍超出上限时按最后访问时间移除最旧直至上限内。
        /// </summary>
        private static void SweepCache<TKey>(ConcurrentDictionary<TKey, CacheEntry> cache)
        {
            // 空闲过期：全扫移除超期条目，过期时长换算为秒表原始刻度（防极端长 TimeSpan 溢出取半程钳制）
            var idleExpiration = EntityMapperCachePolicy.IdleExpiration;
            if (idleExpiration.HasValue)
            {
                var idleTicks = (long)Math.Min(idleExpiration.Value.TotalSeconds * StopwatchClock.Frequency, long.MaxValue / 2);
                var now = StopwatchClock.ElapsedTicks;

                foreach (var pair in cache)
                {
                    if (now - Volatile.Read(ref pair.Value.LastAccessTicks) >= idleTicks)
                        cache.TryRemove(pair.Key, out _);
                }
            }

            // 上限封顶：按最后访问时间移除最旧直至上限内（Ticks 越小越旧；扫描与插入无原子性，上限为软上限）
            var maxEntries = EntityMapperCachePolicy.MaxEntries;
            if (maxEntries.HasValue)
            {
                var overflow = cache.Count - maxEntries.Value;
                if (overflow > 0)
                {
                    var victims = cache
                        .OrderBy(pair => Volatile.Read(ref pair.Value.LastAccessTicks))
                        .Take(overflow)
                        .Select(pair => pair.Key)
                        .ToList();

                    foreach (var key in victims)
                    {
                        cache.TryRemove(key, out _);
                    }
                }
            }
        }

        /// <summary>
        /// 按当前策略立即清扫两个映射缓存。
        /// </summary>
        internal static void SweepCaches()
        {
            SweepCache(MapperCache);
            SweepCache(ProjectionMapperCache);
        }

#if DEBUG
        /// <summary>映射委托缓存条目数（诊断与测试用）。</summary>
        internal static int MapperCacheEntryCount => MapperCache.Count;

        /// <summary>投影映射缓存条目数（诊断与测试用）。</summary>
        internal static int ProjectionMapperCacheEntryCount => ProjectionMapperCache.Count;

        /// <summary>重置两个映射缓存为空，仅供测试与诊断使用。</summary>
        internal static void ClearAllCache()
        {
            MapperCache.Clear();
            ProjectionMapperCache.Clear();
        }
#endif
    }
}
