using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 实体导航属性与对方实体的关联映射单元，承载关系形态（1:1 引用 / 1:N 集合）、双方键列映射、对方实体元数据与导航属性的编译读写委托。
    /// </summary>
    internal sealed class NavigationMetadata
    {
        private readonly Func<object, object> getValueFunc;// 编译的属性读取委托，替代反射 GetValue
        private readonly Action<object, object> setValueFunc;// 编译的属性写入委托，替代反射 SetValue

        /// <summary>
        /// 属性名。
        /// </summary>
        public string PropertyName { get; }

        /// <summary>
        /// 关系类型。
        /// </summary>
        public NavigationType NavigationType { get; }

        /// <summary>
        /// 对方实体类型。
        /// <para>1:N 集合时为集合元素类型，1:1 引用时即对方实体类（导航属性类型）。</para>
        /// </summary>
        public Type TargetType { get; }

        /// <summary>
        /// 对方实体的元数据。
        /// </summary>
        public EntityMetadata TargetEntityMetadata { get; private set; }

        /// <summary>
        /// 本方参与关联的键列元数据。
        /// <para>1:N 集合时为本方主键，1:1 引用时为本方外键。</para>
        /// </summary>
        public ColumnMetadata ThisKeyColumn { get; }

        /// <summary>
        /// 对方参与关联的键列元数据。
        /// <para>1:N 集合时为对方外键，1:1 引用时为对方主键。</para>
        /// </summary>
        public ColumnMetadata OtherKeyColumn { get; }

        /// <summary>
        /// 本方参与关联的键属性名。
        /// </summary>
        public string ThisKey => ThisKeyColumn.PropertyName;

        /// <summary>
        /// 对方参与关联的键属性名。
        /// </summary>
        public string OtherKey => OtherKeyColumn.PropertyName;

        /// <summary>
        /// 由 NavigationMetadataBuilder 解析构建，全部依赖在构建前备齐（TargetEntityMetadata 构建后可能被缓存层规范化重指）。
        /// </summary>
        internal NavigationMetadata(
            PropertyInfo propertyInfo,
            NavigationType navigationType,
            Type targetType,
            EntityMetadata targetEntityMetadata,
            ColumnMetadata thisKeyColumn,
            ColumnMetadata otherKeyColumn)
        {
            // 构建时编译属性读写委托，替代调用时的反射 GetValue/SetValue（导航装配路径的性能优化），每个导航属性仅编译一次
            getValueFunc = ReflectionHelper.CompilePropertyGetter(propertyInfo);
            setValueFunc = ReflectionHelper.CompilePropertySetter(propertyInfo);

            PropertyName = propertyInfo.Name;
            NavigationType = navigationType;
            TargetType = targetType;
            TargetEntityMetadata = targetEntityMetadata;
            ThisKeyColumn = thisKeyColumn;
            OtherKeyColumn = otherKeyColumn;
        }

        /// <summary>
        /// 读取属性的 .NET 原值（不应用转换器）。
        /// </summary>
        /// <param name="entity">实体对象。</param>
        public object GetValue(object entity)
        {
            return getValueFunc(entity);
        }

        /// <summary>
        /// 将 .NET 原值直接设置到属性（不应用转换器）。
        /// </summary>
        /// <param name="entity">实体对象。</param>
        /// <param name="value">要设置的值。</param>
        public void SetValue(object entity, object value)
        {
            setValueFunc(entity, value);
        }

        /// <summary>
        /// 重新指向对方实体的规范元数据实例（构建后由缓存层规范化导航目标引用）。
        /// <para>多线程并发构建时，GetOrAdd 败者线程的实例不进主缓存，但可能被对方实体的导航属性持有；
        /// 下游缓存以 <see cref="ColumnMetadata"/> 引用相等为组合键，两份实例会造成缓存键分裂，故统一重指到规范实例。</para>
        /// </summary>
        internal void SetTargetEntityMetadata(EntityMetadata targetEntityMetadata)
        {
            TargetEntityMetadata = targetEntityMetadata;
        }
    }
}
