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
        /// <para>自引用/循环引用导航的递归构建会查找当前类型，此时主缓存尚无条目，命中登记表即提前返回，避免无限递归栈溢出；
        /// 线程局部存储保证其他线程观察不到半成品实例。</para>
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
        /// <param name="entityType">实体类型。</param>
        public static EntityMetadata GetMetadata(Type entityType)
        {
            Guard.ThrowIfNull(entityType, nameof(entityType));

            // 返回半成品是安全的，递归方只做键解析（查列/主键），不读取导航集合
            if (buildingMetadata != null && buildingMetadata.TryGetValue(entityType, out var building))
                return building;

            var metadata = MetadataCache.GetOrAdd(entityType, BuildEntityMetadata);

            // 返回规范实例前，将各导航属性的 TargetEntityMetadata 重指到主缓存中的规范实例（消除多线程首建竞态）
            NormalizeNavigationTargets(metadata);
            return metadata;
        }

        /// <summary>
        /// 构建单个实体类型的完整映射元数据（表信息、列集合与导航属性）。
        /// </summary>
        /// <param name="entityType">实体类型。</param>
        private static EntityMetadata BuildEntityMetadata(Type entityType)
        {
            // 验证实体类型是否有效
            if (!IsValidEntityType(entityType))
                throw new InvalidOperationException($"实体类型 '{entityType}' 必须是可实例化的引用类型。");

            // 获取表名
            var tableAttr = entityType.GetCustomAttribute<TableAttribute>();
            var tableName = tableAttr?.Name ?? PluralizationHelper.ToPlural(entityType.Name);// 默认使用复数表名

            // 封闭泛型未显式指定表名时，默认表名取自类型 Name（含泛型参数记号 '`'，如 "Entity`1"），
            // 大概率不是期望的物理表名，且部分数据库不接受含 '`' 的标识符；构建期即抛出，强制显式指定 [Table]
            if (tableAttr?.Name == null && entityType.IsGenericType)
                throw new InvalidOperationException(
                    $"实体类型 '{entityType}' 是泛型类型且未显式指定 [Table] 表名，默认表名 '{tableName}' 含泛型参数记号，" +
                    $"可能不被数据库支持，请通过 [Table(\"...\")] 显式指定表名。");

            // 在可读写过滤前校验：带映射特性的只读/索引器属性须在过滤前拦截，否则会被静默漏过
            var properties = entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            ThrowIfMappingAttributeOnUnmappableProperty(entityType, properties);
            properties = properties.Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0).ToArray();

            // 创建实体实例用于读取属性初始值，缺少公共无参构造函数时抛出明确异常
            object entityInstance;
            try
            {
                entityInstance = Activator.CreateInstance(entityType);
            }
            catch (MissingMethodException ex)
            {
                throw new InvalidOperationException($"实体类型 '{entityType}' 必须提供公共无参构造函数，才能构建实体元数据（读取属性初始值）。", ex);
            }
            catch (TargetInvocationException ex)
            {
                // 无参构造函数执行时抛出的异常会被 Activator 包装，还原为原始异常
                throw new InvalidOperationException($"执行实体类型 '{entityType}' 的无参构造函数时发生异常，请检查构造函数实现。", ex.InnerException ?? ex);
            }

            // 构建列元数据并收集特殊列（主键/标识列/并发令牌列，含列名唯一性校验）
            var (columns, primaryKey, identityColumn, concurrencyTokenColumn) = BuildColumns(entityType, entityInstance, properties);

            // 全部属性 [NotMapped] 或只读时无映射列，SELECT/INSERT 生成空列清单，留到首次执行才报 SQL 畸形，构建期即拦
            if (columns.Count == 0)
                throw new InvalidOperationException($"实体类型 '{entityType}' 未定义任何映射列，请检查属性是否被 [NotMapped] 标记或全部为只读。");

            // 必须先设置列再构建导航属性，导航属性的键解析（ThisKey/OtherKey 查找）依赖本方实体的列元数据
            var metadata = new EntityMetadata(
                entityType,
                tableName,
                tableAttr?.Schema,
                primaryKey,
                identityColumn,
                concurrencyTokenColumn);
            metadata.SetColumns(columns);

            // 将列已就绪的实例登记到线程局部表，供自引用/循环引用导航的递归查找提前返回，构建完成后移除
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
        /// <param name="entityType">要检查的类型。</param>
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
        /// 拦截只读属性与索引器声明映射特性的配置错误，命中即抛出。
        /// <para>未声明的只读属性视为计算属性、未映射的索引器视为辅助成员，静默跳过（由调用方负责过滤）。</para>
        /// </summary>
        private static void ThrowIfMappingAttributeOnUnmappableProperty(Type entityType, IEnumerable<PropertyInfo> properties)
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

                foreach (var (attributeType, name) in mappingAttributes)
                {
                    if (property.GetCustomAttribute(attributeType) == null)
                        continue;

                    if (isIndexer)
                        throw new InvalidOperationException($"属性 '{entityType}.{property.Name}' 是索引器属性，不能标记 {name}，索引器没有单值列语义，无法映射为数据库列或导航属性。");

                    throw new InvalidOperationException($"属性 '{entityType}.{property.Name}' 是只读属性，不能标记 {name}，{name} 要求属性可写。");
                }
            }
        }

        /// <summary>
        /// 构建列元数据列表，同时完成列名唯一性校验（不区分大小写，冲突时点名双方），
        /// 并返回主键/标识列/并发令牌列（各自至多一个，重复定义即抛出）。
        /// </summary>
        /// <param name="entityType">实体类型，用于异常消息。</param>
        /// <param name="entityInstance">实体实例，用于读取属性初始值。</param>
        /// <param name="properties">实体类型的所有可读写属性。</param>
        private static (List<ColumnMetadata> Columns, ColumnMetadata PrimaryKey, ColumnMetadata IdentityColumn, ColumnMetadata ConcurrencyTokenColumn) BuildColumns(
            Type entityType,
            object entityInstance,
            PropertyInfo[] properties)
        {
            var columns = new List<ColumnMetadata>();
            ColumnMetadata primaryKey = null;
            ColumnMetadata identityColumn = null;
            ColumnMetadata concurrencyTokenColumn = null;

            // 列名唯一性校验：不同属性映射同一列（不区分大小写）即配置错误
            var columnNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in properties)
            {
                var column = ColumnAttributeResolver.Resolve(entityType, entityInstance, property);
                if (column == null)
                    continue;

                if (columnNames.TryGetValue(column.ColumnName, out var existingProperty))
                    throw new InvalidOperationException($"实体类型 '{entityType}' 的属性 '{existingProperty}' 与 '{property.Name}' 映射了重复的列名 '{column.ColumnName}'，请检查 [Column] 特性配置。");

                columnNames[column.ColumnName] = property.Name;

                if (column.IsPrimaryKey)
                {
                    if (primaryKey != null)
                        throw new InvalidOperationException($"实体类型 '{entityType}' 定义了多个主键，每个实体类型至多一个。");

                    primaryKey = column;
                }

                if (column.IsIdentity)
                {
                    if (identityColumn != null)
                        throw new InvalidOperationException($"实体类型 '{entityType}' 定义了多个标识列，每个实体类型至多一个。");

                    identityColumn = column;
                }

                if (column.IsConcurrencyToken)
                {
                    if (concurrencyTokenColumn != null)
                        throw new InvalidOperationException($"实体类型 '{entityType}' 定义了多个乐观并发令牌列，每个实体类型至多一个。");

                    concurrencyTokenColumn = column;
                }

                columns.Add(column);
            }

            return (columns, primaryKey, identityColumn, concurrencyTokenColumn);
        }

        /// <summary>
        /// 将元数据中各导航属性的 <see cref="NavigationMetadata.TargetEntityMetadata"/> 重指到主缓存中的规范实例，
        /// 消除多线程首建竞态残留的非规范引用，避免下游以引用相等为组合键的缓存分裂。
        /// <para>仅查主缓存（不触发构建）；对方类型尚在构建时保留原引用，待其完成后的下次 GetMetadata 再重指（尽力而为）。</para>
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
