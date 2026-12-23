using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 实体导航属性与对方实体的关联映射单元，承载导航关系类型、双方键列映射与对方实体元数据。
    /// </summary>
    internal sealed class NavigationMetadata
    {
        private readonly Func<object, object> getValueFunc;// 编译的属性读取委托，替代反射 GetValue
        private readonly Action<object, object> setValueFunc;// 编译的属性写入委托，替代反射 SetValue

        /// <summary>
        /// 导航属性的名称。
        /// </summary>
        public string PropertyName { get; }

        /// <summary>
        /// 导航关系类型。
        /// </summary>
        public NavigationType NavigationType { get; }

        /// <summary>
        /// 对方实体类型。
        /// <para>1:N 集合时为集合元素类型，1:1 引用时为对方实体类型。</para>
        /// </summary>
        public Type TargetType { get; }

        /// <summary>
        /// 对方实体类型的元数据。
        /// </summary>
        public EntityMetadata TargetEntityMetadata { get; private set; }

        /// <summary>
        /// 本方参与关联的键列。
        /// </summary>
        public ColumnMetadata ThisKeyColumn { get; }

        /// <summary>
        /// 对方参与关联的键列。
        /// </summary>
        public ColumnMetadata OtherKeyColumn { get; }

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
        /// 读取导航属性原值。
        /// </summary>
        public object GetValue(object entity)
        {
            return getValueFunc(entity);
        }

        /// <summary>
        /// 将原值直接设置到导航属性。
        /// </summary>
        public void SetValue(object entity, object value)
        {
            setValueFunc(entity, value);
        }

        /// <summary>
        /// 将对方实体元数据重指到规范实例，消除多线程首建竞态残留的非规范引用。
        /// </summary>
        internal void SetTargetEntityMetadata(EntityMetadata targetEntityMetadata)
        {
            TargetEntityMetadata = targetEntityMetadata;
        }
    }
}
