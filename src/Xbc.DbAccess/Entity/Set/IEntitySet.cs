using System.Linq.Expressions;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 实体集合接口，提供实体 CRUD（插入/更新/删除/Upsert/批量插入，含单条、批量与条件形态）、主键查找与查询链入口（Where/AsQuery）。
    /// </summary>
    /// <typeparam name="T">实体类型。</typeparam>
    public interface IEntitySet<T> where T : class
    {
        /// <summary>
        /// 根据主键查找实体，主键不存在时返回 null。
        /// </summary>
        Task<T> FindAsync(object key, CancellationToken cancellationToken = default);

        /// <summary>
        /// 按谓词构建实体查询，返回可继续组合的 <see cref="IEntityQuery{T}"/> 查询对象。
        /// </summary>
        /// <param name="predicate">过滤条件表达式。</param>
        IEntityQuery<T> Where(Expression<Func<T, bool>> predicate);

        /// <summary>
        /// 将实体集合转换为无条件的全表查询链，返回可继续组合的 <see cref="IEntityQuery{T}"/> 查询对象。
        /// </summary>
        IEntityQuery<T> AsQuery();

        /// <summary>
        /// 插入实体，返回受影响的行数。
        /// <para>注意：只插入主实体行，不级联写入导航关联的对方实体，导航属性已赋值时同步两端键列，已有值保留不覆盖；
        /// 自增列为默认值时由数据库生成并在插入后取回回填，带显式值时按该值写入，不回填；</para>
        /// <para>配置并发令牌列时生成初始令牌；在用户事务中执行且最终回滚时，已回填的自增 ID 指向不存在的行，应丢弃或重新加载实体。</para>
        /// </summary>
        Task<int> InsertAsync(T entity, CancellationToken cancellationToken = default);

        /// <summary>
        /// 批量插入实体，返回受影响的行数。
        /// <para>注意：每个实体的插入行为与 <see cref="InsertAsync(T, CancellationToken)"/> 一致（只插入主实体行、导航属性已赋值时同步两端键列、配置令牌列时生成初始令牌）；</para>
        /// <para>按方言与列数自动分批执行，除单批多值插入外均在事务中执行，任一实体插入失败时整体回滚；
        /// 在用户事务中执行且最终回滚时，已回填的自增 ID 指向不存在的行，应丢弃或重新加载实体。</para>
        /// </summary>
        Task<int> InsertRangeAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default);

        /// <summary>
        /// 更新实体（按主键匹配），返回受影响的行数。
        /// <para>注意：只更新主实体行，不级联更新导航关联的对方实体，导航属性已赋值时同步两端键列，已有值保留不覆盖；
        /// 更新时全列覆盖（主键与自增列除外），实体须为通过查询加载的完整实体，否则以属性默认值覆盖数据库原值；</para>
        /// <para>配置并发令牌列时校验令牌，影响行数为 0（目标行不存在或令牌已被并发修改）时抛出 <see cref="DbConcurrencyException"/>，更新成功后换发回填新令牌；
        /// 在用户事务中执行且最终回滚时，已回填的新并发令牌与数据库旧令牌不一致，后续实体版更新会误报并发冲突，应丢弃或重新加载实体。</para>
        /// </summary>
        Task<int> UpdateAsync(T entity, CancellationToken cancellationToken = default);

        /// <summary>
        /// 批量更新实体（按主键匹配），返回受影响的行数。
        /// <para>注意：逐条执行更新（每实体一条 UPDATE 语句），每条的更新行为与 <see cref="UpdateAsync(T, CancellationToken)"/> 一致（只更新主实体行、导航属性已赋值时同步两端键列、全列覆盖须完整实体、校验并换发回填并发令牌）；</para>
        /// <para>整批在事务中执行，任一实体更新失败（含并发冲突）时整体回滚，已处理实体恢复旧并发令牌使内存状态与数据库一致（1:1 键列同步的内存变更不随回滚恢复）；
        /// 在用户事务中执行且最终回滚时，已回填的新并发令牌与数据库旧令牌不一致，后续实体版更新会误报并发冲突，应丢弃或重新加载实体。</para>
        /// </summary>
        Task<int> UpdateRangeAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default);

        /// <summary>
        /// 将满足指定谓词的所有行的指定列更新为赋值表达式的值，返回受影响的行数。
        /// <para>注意：赋值表达式仅支持匿名类型与对象初始化器（不支持元组与带参构造函数形态），赋值到主键列、自增列、导航属性或重复赋值同一列时将抛出异常；</para>
        /// <para>不同步导航属性键列；不校验并发令牌，但配置令牌列时换发新随机令牌（无实体引用不回填），使持有旧令牌的实体在后续实体版更新中检出冲突。</para>
        /// </summary>
        /// <typeparam name="TValues">赋值载体类型（匿名类型或实体类型）。</typeparam>
        /// <param name="assignment">赋值表达式，如 <c>x => new { Age = 18 }</c>。</param>
        /// <param name="predicate">条件表达式，如 <c>x => x.Name == "Alice"</c>。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<int> UpdateAsync<TValues>(Expression<Func<T, TValues>> assignment, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default);

        /// <summary>
        /// 删除实体（按主键匹配），返回受影响的行数。
        /// <para>注意：只删除主实体行，不级联删除导航关联的对方实体，被外键引用的行由数据库外键约束拒绝删除；</para>
        /// <para>配置并发令牌列时校验令牌，影响行数为 0（目标行不存在或令牌已被并发修改）时抛出 <see cref="DbConcurrencyException"/>。</para>
        /// </summary>
        Task<int> DeleteAsync(T entity, CancellationToken cancellationToken = default);

        /// <summary>
        /// 批量删除实体（按主键匹配），返回受影响的行数。
        /// <para>注意：只删除主实体行，不级联删除导航关联的对方实体，被外键引用的行由数据库外键约束拒绝删除；</para>
        /// <para>配置并发令牌列时退化为事务内逐条删除并逐行校验，任一冲突抛 <see cref="DbConcurrencyException"/> 并整体回滚。</para>
        /// </summary>
        Task<int> DeleteRangeAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default);

        /// <summary>
        /// 删除满足指定谓词的所有行，返回受影响的行数。
        /// <para>注意：只删除主实体行，不级联删除导航关联的对方实体，被外键引用的行由数据库外键约束拒绝删除；不校验并发令牌，删除范围完全由谓词定义。</para>
        /// </summary>
        Task<int> DeleteAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default);

        /// <summary>
        /// Upsert 实体（存在则更新，不存在则插入，冲突键为实体主键），返回受影响的行数。
        /// <para>注意：只处理主实体行，不级联写入导航关联的对方实体，导航属性已赋值时同步两端键列，已有值保留不覆盖；
        /// 更新列覆盖除主键、自增列外的全部列，调用方需自行避免覆盖并发修改；
        /// 不校验并发令牌，配置令牌列时每次 Upsert 换发新令牌写入（插入路径即新行初始令牌，更新路径使旧令牌失效），写入失败时恢复实体旧令牌；</para>
        /// <para>自增主键为默认值时直接走普通插入路径（不使用方言 upsert 语句）并回填生成的 ID，带显式值时按该值参与冲突判定（无需回填）；
        /// 个别方言（如 MySQL）的冲突判定覆盖所有唯一键（不只主键），且更新路径的受影响行数返回 2，其余方言为严格主键冲突。</para>
        /// </summary>
        Task<int> UpsertAsync(T entity, CancellationToken cancellationToken = default);

        /// <summary>
        /// 批量插入实体，面向大批量数据的高性能写入，返回已插入的行数。
        /// <para>注意：只插入主实体行，不级联写入导航关联的对方实体，导航属性已赋值时同步两端键列；
        /// 自增列被忽略且不回填生成的 ID，需回填 ID 请改用 <see cref="InsertRangeAsync(IEnumerable{T}, CancellationToken)"/>；
        /// 整批在事务中执行（已有活动事务时自动嵌套为保存点子事务）；
        /// 部分方言默认不校验 CHECK/外键约束、不触发触发器，NULL 值按字面写入。</para>
        /// </summary>
        Task<long> BulkInsertAsync(IEnumerable<T> entities, BulkInsertOptions options = null, CancellationToken cancellationToken = default);
    }
}
