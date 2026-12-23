using System.Collections.Concurrent;
using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 实体元数据缓存，通过反射解析实体类型的特性标注，构建并缓存元数据。
    /// </summary>
    internal static class EntityMetadataCache
    {
        /// <summary>
        /// 当前线程构建中的半成品元数据登记表（列已就绪、导航属性尚在构建）。
        /// <para>自引用/循环引用导航的递归构建会查找当前类型，此时主缓存尚无条目，命中登记表时提前返回，避免无限递归导致栈溢出；
        /// 登记表线程隔离，其他线程观察不到半成品实例。</para>
        /// </summary>
        [ThreadStatic]
        private static Dictionary<Type, EntityMetadata> buildingMetadata;

        /// <summary>
        /// 元数据缓存：实体类型 → 实体元数据。
        /// </summary>
        private static readonly ConcurrentDictionary<Type, EntityMetadata> MetadataCache = new ConcurrentDictionary<Type, EntityMetadata>();

        /// <summary>
        /// 获取实体元数据，缓存未命中时构建。
        /// </summary>
        public static EntityMetadata GetMetadata(Type entityType)
        {
            // 返回半成品是安全的，递归方只做键解析（查列/主键），不读取导航集合
            if (buildingMetadata != null && buildingMetadata.TryGetValue(entityType, out var building))
                return building;

            var metadata = MetadataCache.GetOrAdd(entityType, BuildEntityMetadata);

            // 返回规范实例前，将各导航属性的 TargetEntityMetadata 重指到主缓存中的规范实例（消除多线程首建竞态）
            NormalizeNavigationTargets(metadata);
            return metadata;
        }

        /// <summary>
        /// 构建单个实体类型的完整映射元数据。
        /// </summary>
        private static EntityMetadata BuildEntityMetadata(Type entityType)
        {
            // 验证实体类型是否有效
            if (!IsValidEntityType(entityType))
                throw new InvalidOperationException($"实体类型 '{entityType}' 必须是可实例化的引用类型。");

            // 获取表名
            var tableAttr = entityType.GetCustomAttribute<TableAttribute>();
            var tableName = tableAttr?.Name ?? PluralizationHelper.ToPlural(entityType.Name);// 默认使用复数表名

            // 封闭泛型的默认表名取自类型 Name，含泛型记号 '`'（如 "Box`1"），这不是合法的物理表名且多封闭形态会撞名，需强制显式指定 [Table]
            if (tableAttr?.Name == null && entityType.IsGenericType)
                throw new InvalidOperationException($"实体类型 '{entityType}' 是泛型类型，默认表名 '{tableName}' 含泛型参数记号，请通过 [Table(\"...\")] 显式指定表名。");

            // 在可读写过滤前校验：带映射特性的只读/索引器属性须在过滤前拦截，否则会被静默漏过
            var properties = entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            ThrowIfMappingOnUnmappable(entityType, properties);
            properties = properties.Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0).ToArray();

            // 创建实体对象用于读取属性初始值
            object entityInstance;
            try
            {
                entityInstance = Activator.CreateInstance(entityType);
            }
            catch (MissingMethodException ex)
            {
                throw new InvalidOperationException($"实体类型 '{entityType}' 必须提供公共无参构造函数。", ex);
            }
            catch (TargetInvocationException ex)
            {
                throw new InvalidOperationException($"执行实体类型 '{entityType}' 的无参构造函数时发生异常。", ex.InnerException ?? ex);
            }

            // 构建列元数据并收集特殊列（主键/自增列/并发令牌列，含列名唯一性校验）
            var (columns, primaryKey, identity, concurrencyToken) = BuildColumns(entityType, entityInstance, properties);
            if (columns.Count == 0)
                throw new InvalidOperationException($"实体类型 '{entityType}' 未定义任何映射列。");

            // 必须先设置列元数据再构建导航属性，导航属性的键解析（ThisKey/OtherKey 查找）依赖本方实体的列元数据
            var metadata = new EntityMetadata(
                entityType,
                tableName,
                tableAttr?.Schema,
                primaryKey,
                identity,
                concurrencyToken);
            metadata.SetColumns(columns);

            // 将列元数据已就绪的实例登记到线程局部表，供自引用/循环引用导航的递归查找提前返回，构建完成后移除
            var building = buildingMetadata ?? (buildingMetadata = new Dictionary<Type, EntityMetadata>());
            building[entityType] = metadata;

            // 构建导航属性元数据
            List<NavigationMetadata> navigations;
            try
            {
                navigations = properties
                    .Select(property => NavigationAttributeResolver.Resolve(metadata, property))
                    .Where(navigation => navigation != null)
                    .ToList();
            }
            finally
            {
                // 无论成败均移除登记，残留条目会遮蔽主缓存并污染失败重试
                building.Remove(entityType);
            }

            metadata.SetNavigations(navigations);
            return metadata;
        }

        /// <summary>
        /// 检查指定的类型是否可作为实体类型（可实例化的封闭引用类型）。
        /// </summary>
        public static bool IsValidEntityType(Type entityType)
        {
            if (entityType.IsInterface || entityType.IsAbstract || entityType.IsValueType)
                return false;

            // 未闭合泛型无法实例化也无法解析属性签名
            if (entityType.ContainsGenericParameters)
                return false;

            if (entityType == typeof(string) || entityType == typeof(object))
                return false;

            if (TypeHelper.IsAnonymousType(entityType))
                return false;

            if (typeof(Delegate).IsAssignableFrom(entityType))
                return false;

            if (entityType.IsArray)
                return false;

            if (TypeHelper.IsGenericEnumerable(entityType, out _) || typeof(System.Collections.IEnumerable).IsAssignableFrom(entityType))
                return false;

            return true;
        }

        /// <summary>
        /// 拦截只读属性与索引器声明映射特性的配置错误。
        /// </summary>
        private static void ThrowIfMappingOnUnmappable(Type entityType, IEnumerable<PropertyInfo> properties)
        {
            var mappingAttributes = new[]
            {
                (typeof(PrimaryKeyAttribute), "[PrimaryKey]"),
                (typeof(ColumnAttribute), "[Column]"),
                (typeof(NavigationAttribute), "[Navigation]")
            };

            foreach (var property in properties)
            {
                var isReadOnly = !property.CanWrite;
                var isIndexer = property.GetIndexParameters().Length > 0;

                if (!isReadOnly && !isIndexer)
                    continue;

                // 只读属性与索引器属性不能标记任何映射特性
                foreach (var (attributeType, name) in mappingAttributes)
                {
                    if (property.GetCustomAttribute(attributeType) == null)
                        continue;

                    if (isIndexer)
                        throw new InvalidOperationException($"属性 '{entityType}.{property.Name}' 是索引器属性，不能标记 {name}。");

                    throw new InvalidOperationException($"属性 '{entityType}.{property.Name}' 是只读属性，不能标记 {name}。");
                }
            }
        }

        /// <summary>
        /// 构建列元数据列表，完成列名唯一性校验，并返回主键/自增列/并发令牌列（各自至多一个，重复定义抛出异常）。
        /// </summary>
        /// <param name="entityType">实体类型，用于异常消息。</param>
        /// <param name="entityInstance">实体实例，用于读取属性初始值。</param>
        /// <param name="properties">实体类型的所有可读写属性。</param>
        private static (List<ColumnMetadata> Columns, ColumnMetadata PrimaryKey, ColumnMetadata Identity, ColumnMetadata ConcurrencyToken) BuildColumns(Type entityType, object entityInstance, PropertyInfo[] properties)
        {
            var columns = new List<ColumnMetadata>();
            ColumnMetadata primaryKey = null;
            ColumnMetadata identity = null;
            ColumnMetadata concurrencyToken = null;

            // 列名唯一性校验：不同属性映射到同一列（不区分大小写）时抛出异常
            var columnNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in properties)
            {
                var column = ColumnAttributeResolver.Resolve(entityType, entityInstance, property);
                if (column == null)
                    continue;

                if (columnNames.TryGetValue(column.ColumnName, out var existingProperty))
                    throw new InvalidOperationException($"实体类型 '{entityType}' 的属性 '{existingProperty}' 与 '{property.Name}' 映射了重复的列名 '{column.ColumnName}'。");

                if (column.IsPrimaryKey)
                {
                    if (primaryKey != null)
                        throw new InvalidOperationException($"实体类型 '{entityType}' 定义了多个主键，每个实体类型至多一个。");

                    primaryKey = column;
                }

                if (column.IsIdentity)
                {
                    if (identity != null)
                        throw new InvalidOperationException($"实体类型 '{entityType}' 定义了多个自增列，每个实体类型至多一个。");

                    identity = column;
                }

                if (column.IsConcurrencyToken)
                {
                    if (concurrencyToken != null)
                        throw new InvalidOperationException($"实体类型 '{entityType}' 定义了多个乐观并发令牌列，每个实体类型至多一个。");

                    concurrencyToken = column;
                }

                columnNames[column.ColumnName] = property.Name;
                columns.Add(column);
            }

            return (columns, primaryKey, identity, concurrencyToken);
        }

        /// <summary>
        /// 将元数据中各导航属性的 <see cref="NavigationMetadata.TargetEntityMetadata"/> 重指到主缓存中的规范实例，
        /// 消除多线程首建竞态残留的非规范引用，避免下游以引用相等为组合键的缓存分裂。
        /// </summary>
        /// <param name="metadata">主缓存中的规范元数据实例。</param>
        private static void NormalizeNavigationTargets(EntityMetadata metadata)
        {
            var navigations = metadata.Navigations;
            if (navigations == null || navigations.Count == 0)
                return;

            foreach (var navigation in navigations)
            {
                if (MetadataCache.TryGetValue(navigation.TargetType, out var canonical) &&
                    !ReferenceEquals(canonical, navigation.TargetEntityMetadata))
                {
                    navigation.SetTargetEntityMetadata(canonical);
                }
            }
        }
    }
}
