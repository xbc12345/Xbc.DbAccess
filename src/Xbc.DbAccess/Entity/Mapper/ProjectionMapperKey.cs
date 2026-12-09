using System.Reflection;
using System.Runtime.CompilerServices;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 投影缓存键，列元数据、字段类型、成员绑定与绑定构造函数按序全等才视为同一键。
    /// </summary>
    internal readonly struct ProjectionMapperKey : IEquatable<ProjectionMapperKey>
    {
        private readonly Type entityType;
        private readonly Type resultType;
        private readonly ColumnMetadata[] columns;
        private readonly Type[] fieldTypes;

        // 绑定的目标成员，仅对象初始化器形态非 null
        private readonly MemberInfo[] members;

        // 装配构造函数，仅单列标量形态为 null
        private readonly ConstructorInfo constructor;

        /// <summary>
        /// 构造投影缓存键。
        /// </summary>
        public ProjectionMapperKey(
            Type entityType,
            Type resultType,
            ColumnMetadata[] columns,
            Type[] fieldTypes,
            MemberInfo[] members,
            ConstructorInfo constructor)
        {
            this.entityType = entityType;
            this.resultType = resultType;
            this.columns = columns;
            this.fieldTypes = fieldTypes;
            this.members = members;
            this.constructor = constructor;
        }

        /// <summary>
        /// 比较投影缓存键是否相等。
        /// </summary>
        public bool Equals(ProjectionMapperKey other)
        {
            if (entityType != other.entityType
                || resultType != other.resultType
                || columns.Length != other.columns.Length
                || members == null != (other.members == null)
                || constructor != other.constructor)
            {
                return false;
            }

            for (int i = 0; i < columns.Length; i++)
            {
                // 列元数据与成员绑定均为解析产物且 CLR 驻留，引用即身份；Type 为 CLR 驻留的全局唯一实例，== 即类型语义比较
                if (!ReferenceEquals(columns[i], other.columns[i]) || fieldTypes[i] != other.fieldTypes[i])
                    return false;

                // 成员绑定与列数组平行（同长）
                if (members != null && !ReferenceEquals(members[i], other.members[i]))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// 比较投影缓存键是否相等。
        /// </summary>
        public override bool Equals(object obj)
        {
            return obj is ProjectionMapperKey other && Equals(other);
        }

        /// <summary>
        /// 获取投影缓存键的哈希码。
        /// </summary>
        public override int GetHashCode()
        {
            unchecked
            {
                var hash = entityType.GetHashCode();
                hash = hash * 31 + resultType.GetHashCode();
                hash = hash * 31 + (constructor?.GetHashCode() ?? 0);

                for (int i = 0; i < columns.Length; i++)
                {
                    hash = hash * 31 + RuntimeHelpers.GetHashCode(columns[i]);
                    hash = hash * 31 + fieldTypes[i].GetHashCode();

                    // 成员绑定与列数组平行，在第 i 列位置紧邻混入，成分序与 Equals 比较序一致
                    if (members != null)
                        hash = hash * 31 + RuntimeHelpers.GetHashCode(members[i]);
                }

                return hash;
            }
        }
    }
}
