using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using Xbc.DbAccess.Common;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 列元数据：实体属性与数据库列的映射单元，承载列配置（列名、主键/标识列、<c>DbType</c>、DBNull 处理）
    /// 与属性行为（编译的读写委托、初始值、转换器链、自增 ID 回填）。经 <see cref="Builder"/> 构建后不可修改。
    /// </summary>
    internal sealed class ColumnMetadata
    {
        /// <summary>
        /// 值类型默认值缓存，避免默认值判定热路径的反射分配。
        /// </summary>
        private static readonly ConcurrentDictionary<Type, object> defaultValueCache = new ConcurrentDictionary<Type, object>();

        private readonly PropertyInfo propertyInfo;// 属性信息
        private readonly Func<object, object> getter;// 编译的属性读取委托，替代反射 GetValue
        private readonly Action<object, object> setter;// 编译的属性写入委托，替代反射 SetValue
        private Func<object, object> convertToFunc;// 编译的转换器写入委托，替代反射 Invoke

        /// <summary>
        /// 属性名。
        /// </summary>
        public string PropertyName => propertyInfo.Name;

        /// <summary>
        /// 属性类型。
        /// </summary>
        public Type PropertyType => propertyInfo.PropertyType;

        /// <summary>
        /// 若属性类型为可空值类型，则为其基础类型；否则为 null。
        /// </summary>
        public Type UnderlyingType { get; private set; }

        /// <summary>
        /// 列名。
        /// </summary>
        public string ColumnName { get; private set; }

        /// <summary>
        /// 是否为主键。
        /// </summary>
        public bool IsPrimaryKey { get; private set; }

        /// <summary>
        /// 是否为标识列。
        /// </summary>
        public bool IsIdentity { get; private set; }

        /// <summary>
        /// 是否为乐观并发令牌列（每实体至多一列）。
        /// </summary>
        public bool IsConcurrencyToken { get; private set; }

        /// <summary>
        /// 当数据库值为 DBNull 时的处理方式。
        /// </summary>
        public DbNullHandling DbNullHandling { get; private set; }

        /// <summary>
        /// 属性的初始值（如 <c>int Age { get; set; } = 18</c> 为 18，而非 0），用于 SkipAssignment 场景。
        /// 实体类型缺少公共无参构造函数时构建元数据抛 <see cref="InvalidOperationException"/>。
        /// </summary>
        public object InitialValue { get; private set; }

        /// <summary>
        /// 数据库列类型，用于指定属性对应的数据库列的实际类型。
        /// 若未指定，默认根据 .NET 类型自动推断。
        /// </summary>
        public DbType? DbType { get; private set; }

        /// <summary>
        /// 自定义类型转换器类型。
        /// </summary>
        public Type ConverterType { get; private set; }

        /// <summary>
        /// 自定义类型转换器实例（构建元数据时创建，读写路径共用）。
        /// </summary>
        public object ConverterInstance { get; private set; }

        /// <summary>
        /// 自定义类型转换器的 ConvertFrom 方法信息。
        /// </summary>
        public MethodInfo ConvertFromMethod { get; private set; }

        /// <summary>
        /// 自定义类型转换器的 ConvertTo 方法信息。
        /// </summary>
        public MethodInfo ConvertToMethod { get; private set; }

        /// <summary>
        /// 枚举列是否以名称字符串存储（写入 <see cref="Enum.ToString()"/>，读取按名称解析）。
        /// </summary>
        public bool EnumAsString { get; private set; }

        /// <summary>
        /// 列是否以 JSON 文本存储复杂类型属性（写入序列化字符串，读取按属性类型反序列化）。
        /// </summary>
        public bool IsJson { get; private set; }

        /// <summary>
        /// 列的存储值是否经转换器变换（列级 <c>[Column(ConverterType)]</c> 或全局注册），此时存储值与属性值不同。
        /// <para>谓词值域语义按本判据分流：值域形态（等值/比较/IN/LIKE/判空/字符串变换）的值侧
        /// 经列转换链（<c>ConvertToDb</c>）与存储值同域比较，LIKE 在转换产物上转义并追加通配符；
        /// 计数域值（Length/日期部分数值/Math 包裹的数值）原样绑定不经转换链；空串内联排除本属性列（须参数化与存储值同域）。</para>
        /// <para>存储值与属性值的结构保持性由转换器实现方保证。</para>
        /// <para>拒绝侧消费场景：排序/聚合键解析按本属性拦截（存储值序与属性值序可能不一致）。</para>
        /// <para>JSON 列与并发令牌由各自专属检查先行拒绝（WHERE 列解析、排序/聚合守卫），不经本判据；
        /// 枚举（名称字符串/数值）映射语义确定不触发。</para>
        /// <para>全局转换器按 <see cref="DbValueConverterRegistry"/> 当前注册状态动态判定。</para>
        /// </summary>
        public bool HasConverterTransform => ConverterType != null
            || DbValueConverterRegistry.GetToDbValueConverter(UnderlyingType ?? PropertyType) != null;

        private ColumnMetadata(PropertyInfo propertyInfo, object converterInstance)
        {
            this.propertyInfo = propertyInfo ?? throw new ArgumentNullException(nameof(propertyInfo));
            ConverterInstance = converterInstance;

            // 构建时编译属性读写委托，替代调用时的反射 GetValue/SetValue（写路径与装配路径的性能优化）。
            // 编译产物等价于手写代码：
            //   getter = instance => (object)((Person)instance).Name;
            //   setter = (instance, value) => ((Person)instance).Name = (string)value;
            // 每个属性仅在构建元数据时编译一次，之后每次读写都是普通委托调用，无反射开销

            // 委托签名以 object 传递实例与值（元数据不感知具体实体类型）
            var instanceParameter = Expression.Parameter(typeof(object), "instance");
            var valueParameter = Expression.Parameter(typeof(object), "value");

            // 将 object 实例转换为属性声明类型，等价于 ((Person)instance)。
            // 使用 DeclaringType 而非实体类型：属性可能声明在基类上，派生类实例转到基类引用后同样可以访问
            var castInstance = Expression.Convert(instanceParameter, propertyInfo.DeclaringType);

            // getter：读取属性后装箱为 object（值类型属性需要装箱），等价于 (object)((Person)instance).Name
            var getterBody = Expression.Convert(Expression.Property(castInstance, propertyInfo), typeof(object));
            getter = Expression.Lambda<Func<object, object>>(getterBody, instanceParameter).Compile();

            // setter：等价于 ((Person)instance).Name = (string)value
            var setterBody = Expression.Assign(
                Expression.Property(castInstance, propertyInfo),// 赋值左侧：类型化实例上的属性
                Expression.Convert(valueParameter, propertyInfo.PropertyType));// 赋值右侧：将传入的 object 拆箱/转换为属性类型
            setter = Expression.Lambda<Action<object, object>>(setterBody, instanceParameter, valueParameter).Compile();
        }

        /// <summary>
        /// 编译自定义转换器 <see cref="ConvertToMethod"/> 的写入调用委托，由 <see cref="Builder.Build"/> 在全部属性初始化完成后调用一次。
        /// </summary>
        internal void CompileConvertToDelegate()
        {
            if (ConvertToMethod == null)
                return;

            // 编译产物等价于手写代码：value => (object)converterInstance.ConvertTo((TParam)value)
            // 转换器实例常量须显式转换到方法声明类型才能作为调用目标；
            // 值参数按方法参数类型（而非属性类型）转换：装箱 Nullable 与装箱基础类型的运行时类型相同，
            // 方法签名按基础类型声明，直接转换到方法参数类型才能完成拆箱
            var valueParameter = Expression.Parameter(typeof(object), "value");
            var body = Expression.Convert(
                Expression.Call(
                    Expression.Convert(Expression.Constant(ConverterInstance), ConvertToMethod.DeclaringType),
                    ConvertToMethod,
                    Expression.Convert(valueParameter, ConvertToMethod.GetParameters()[0].ParameterType)),
                typeof(object));

            convertToFunc = Expression.Lambda<Func<object, object>>(body, valueParameter).Compile();
        }

        #region 读取、设置和转换属性值
        /// <summary>
        /// 读取实体的属性原始值（.NET 类型，不应用任何转换器）。
        /// </summary>
        /// <param name="entity">实体对象。</param>
        /// <returns>属性的 .NET 原始值。</returns>
        public object GetValue(object entity)
        {
            return getter(entity);
        }

        /// <summary>
        /// 将 .NET 原始值直接设置到实体属性（不应用任何转换器）。
        /// </summary>
        /// <param name="entity">实体对象。</param>
        /// <param name="value">要设置的 .NET 原始值。</param>
        public void SetValue(object entity, object value)
        {
            setter(entity, value);
        }

        /// <summary>
        /// 判断实体上本列的属性值是否为该列类型的默认值（如 int 的 0，引用类型的 null）。
        /// <para>可空值类型按基础类型比较默认值：装箱的可空值类型非 null 时即基础类型实例（int? 的 0 装箱为 int），
        /// 以 Nullable 创建默认值会得到 null，误把 0 判为非默认值。</para>
        /// </summary>
        /// <param name="entity">实体对象。</param>
        /// <returns>值为 null 或该列类型的默认值时返回 true。</returns>
        public bool IsDefaultValue(object entity)
        {
            var value = getter(entity);
            if (value == null)
                return true;

            var type = UnderlyingType ?? PropertyType;
            if (type.IsValueType)
                return value.Equals(defaultValueCache.GetOrAdd(type, Activator.CreateInstance));

            return false;
        }

        /// <summary>
        /// 回填插入后的自增 ID 到实体，仅在数值类型间做兼容转换后直接赋值，不走转换器链。
        /// </summary>
        /// <param name="entity">实体对象。</param>
        /// <param name="dbValue">数据库返回的自增 ID（不会是 DBNull）。</param>
        public void BackfillIdentity(object entity, object dbValue)
        {
            // 部分提供程序的自增 ID 读取结果与属性类型不一致（如 SQLite LAST_INSERT_ROWID() 恒返回 Int64），需在数值类型间做兼容转换后再赋值
            if (dbValue != null && !PropertyType.IsInstanceOfType(dbValue) && dbValue is IConvertible)
                dbValue = Convert.ChangeType(dbValue, UnderlyingType ?? PropertyType);

            setter(entity, dbValue);
        }

        /// <summary>
        /// 获取实体属性值（已转换为数据库值）：读属性原值后经 <see cref="ConvertToDb"/> 转换（含主键/自增/令牌短路）。
        /// </summary>
        /// <param name="entity">实体对象。</param>
        /// <returns>转换后的数据库值。</returns>
        public object GetValueForDb(object entity)
        {
            var propertyValue = getter(entity);
            return ConvertToDb(propertyValue);
        }

        /// <summary>
        /// 将属性值转换为数据库值。
        /// <para>主键/并发令牌/自增列的值由框架直接读写（构建期已禁止携带列级存储开关，与角色开关互斥），非 null 值原样返回；</para>
        /// <para>非主键列依次应用列级存储开关（EnumAsString/IsJson，与 ConverterType 三者互斥）、转换器（列级显式优先于全局注册，两者可同时配置）与标准类型对齐。</para>
        /// <para>转换链有两种消费终点：参数化终点经 <see cref="CreateParameterForProperty(IDbParameterBuilder, string, object)"/>（转换 + DbType 判定一次完成，
        /// 写路径与等值/比较/IN/判空等值域谓词）；中间产物终点直接取转换文本继续加工，LIKE 将产物转义、
        /// 追加通配符后以无 DbType 直绑（模式非属性域原值，须绕开列 DbType 绑定）。</para>
        /// <para>本方法 internal 仅为中间产物消费而开放，唯一消费方是谓词翻译的 LIKE 通路。</para>
        /// </summary>
        /// <param name="propertyValue">属性值。</param>
        /// <returns>转换后的数据库值。</returns>
        internal object ConvertToDb(object propertyValue)
        {
            // null 值统一转换为 DBNull（含主键列）：可空值类型为 null 时，转换器入口的强制转换（拆箱）会抛 NullReferenceException
            if (propertyValue == null)
                return DBNull.Value;

            // 主键/并发令牌/自增列的值由框架直接读写（主键流转、令牌由框架生成 Guid 字节、自增由数据库生成）：
            // 构建期已禁止角色列携带列级存储开关，全局转换器按类型注册仍可能误命中（整数自增列、byte[] 令牌列），原样返回保持存储语义
            if (IsPrimaryKey || IsIdentity || IsConcurrencyToken)
                return propertyValue;

            // 1. 列级存储格式开关：EnumAsString/IsJson/ConverterType 三者互斥（元数据构建期校验，任意组合显式失败），显式列配置优先于按类型注册的全局转换器
            if (EnumAsString)
            {
                // 枚举实例（常规写入、谓词枚举常量）直接取名称；弱类型字符串枚举名（List<object>{ "Draft" } 等
                // 经非泛型 Contains/等值比较带入）按名称解析（忽略大小写），解析失败抛 ArgumentException，
                // 不静默直通绑定名称字符串（与存储域比对永不命中）；谓词路径传入的值可能已被表达式编译器
                // 底层化为整数（Convert 节点求值结果），其余形态按枚举类型重建实例
                var enumType = UnderlyingType ?? PropertyType;
                var enumValue = propertyValue as Enum;
                if (enumValue == null)
                {
                    if (propertyValue is string enumName)
                    {
                        try
                        {
                            enumValue = (Enum)Enum.Parse(enumType, enumName, ignoreCase: true);
                        }
                        catch (ArgumentException ex)
                        {
                            throw new ArgumentException($"枚举值 '{enumName}' 不是枚举类型 '{enumType.Name}' 的有效名称，无法按名称解析。", ex);
                        }
                    }
                    else
                    {
                        enumValue = (Enum)Enum.ToObject(enumType, propertyValue);
                    }
                }

                return enumValue.ToString();
            }

            if (IsJson)
                return JsonColumnSerializer.Serialize(propertyValue, PropertyType);

            // 2. 转换器族（列级与全局可同时配置，列级显式优先）：自定义转换器构建期已固化为编译委托
            if (convertToFunc != null)
                return convertToFunc(propertyValue);

            // 全局转换器（使用 UnderlyingType 以匹配可空类型的底层类型）
            var globalConverter = DbValueConverterRegistry.GetToDbValueConverter(UnderlyingType ?? PropertyType);
            if (globalConverter != null)
                return globalConverter(propertyValue);

            // 3. 标准类型对齐：值可能经表达式求值的类型提升偏离列类型（char 列 == 'A' 提升为 int、int 列 == 3.7
            //    以 double 到达），先按列类型无损对齐；有损舍入与窄化超范围保持原值交存储层裁决
            return EntityValueConverter.ToDbValue(propertyValue, UnderlyingType ?? PropertyType);
        }
        #endregion

        #region 创建参数
        /// <summary>
        /// 将属性域值经列转换链（<see cref="ConvertToDb"/>）转换后参数化，参数名以列名为基名经分配器分配（清洗与撞名让位收口在分配器内）。
        /// <para>基名带后缀的形态（IN 的列名_索引、旧令牌的列名_Old）由调用方经分配器分配后走字符串参数名重载。</para>
        /// </summary>
        /// <param name="parameterBuilder">参数构建器。</param>
        /// <param name="allocator">参数名分配器（与同语句其他参数源共享同一实例）。</param>
        /// <param name="propertyValue">属性域值。</param>
        /// <returns>构建完成的参数。</returns>
        public DbParameter CreateParameterForProperty(IDbParameterBuilder parameterBuilder, ParameterNameAllocator allocator, object propertyValue)
        {
            return CreateParameterForDbValue(parameterBuilder, allocator.Allocate(ColumnName), ConvertToDb(propertyValue));
        }

        /// <summary>
        /// 将属性域值经列转换链（<see cref="ConvertToDb"/>）转换后参数化，参数名由调用方给定（IN 的列名_索引后缀等形态由参数名承载）。
        /// <para>DbType 判定规则与「判定基于转换产物而非属性域值」的原因见 <see cref="CreateParameterForDbValue(IDbParameterBuilder, string, object)"/>。</para>
        /// </summary>
        /// <param name="parameterBuilder">参数构建器。</param>
        /// <param name="parameterName">参数名。</param>
        /// <param name="propertyValue">属性域值。</param>
        /// <returns>构建完成的参数。</returns>
        public DbParameter CreateParameterForProperty(IDbParameterBuilder parameterBuilder, string parameterName, object propertyValue)
        {
            return CreateParameterForDbValue(parameterBuilder, parameterName, ConvertToDb(propertyValue));
        }

        /// <summary>
        /// 从实体参数化本列：读实体属性值（<see cref="GetValue"/>）经列转换链（<see cref="ConvertToDb"/>）转换后参数化，
        /// 参数名以列名为基名经分配器分配。属性取值与参数化收口为一个调用，杜绝「A 列取值、B 列参数化」的错配。
        /// </summary>
        /// <param name="parameterBuilder">参数构建器。</param>
        /// <param name="allocator">参数名分配器（与同语句其他参数源共享同一实例）。</param>
        /// <param name="entity">实体对象。</param>
        /// <returns>构建完成的参数。</returns>
        public DbParameter CreateParameterForEntity(IDbParameterBuilder parameterBuilder, ParameterNameAllocator allocator, object entity)
        {
            return CreateParameterForDbValue(parameterBuilder, allocator.Allocate(ColumnName), GetValueForDb(entity));
        }

        /// <summary>
        /// <see cref="CreateParameterForEntity(IDbParameterBuilder, ParameterNameAllocator, object)"/> 的参数名给定形态（多值批次的列名_行号等）：参数名由调用方经分配器分配
        /// （裸名，方言前缀由参数构建器补齐），其余同列名基名重载。
        /// </summary>
        /// <param name="parameterBuilder">参数构建器。</param>
        /// <param name="parameterName">参数名（裸名，经分配器分配）。</param>
        /// <param name="entity">实体对象。</param>
        /// <returns>构建完成的参数。</returns>
        public DbParameter CreateParameterForEntity(IDbParameterBuilder parameterBuilder, string parameterName, object entity)
        {
            return CreateParameterForDbValue(parameterBuilder, parameterName, GetValueForDb(entity));
        }

        /// <summary>
        /// <see cref="CreateParameterForDbValue(IDbParameterBuilder, string, object)"/> 的简便形态：参数名以列名为基名经分配器分配（清洗与撞名让位收口在分配器内）。
        /// <para>基名带后缀的形态（IN 的列名_索引等）由调用方经分配器分配后走字符串参数名重载。</para>
        /// </summary>
        /// <param name="parameterBuilder">参数构建器。</param>
        /// <param name="allocator">参数名分配器（与同语句其他参数源共享同一实例）。</param>
        /// <param name="dbValue">数据库域值（转换链产物或框架托管列原样值）。</param>
        /// <returns>构建完成的参数。</returns>
        internal DbParameter CreateParameterForDbValue(IDbParameterBuilder parameterBuilder, ParameterNameAllocator allocator, object dbValue)
        {
            return CreateParameterForDbValue(parameterBuilder, allocator.Allocate(ColumnName), dbValue);
        }

        /// <summary>
        /// 将数据库域值直接参数化：跳过转换链，仅保留 DbType 判定。
        /// <para>合法入参：转换链产物（<see cref="ConvertToDb"/> 的返回值、LIKE 转义等加工后的存储域文本），
        /// 或属性域与存储域恒等的框架托管列原样值（并发令牌的 Guid 字节等——构建期禁配转换，直绑即是语义）。</para>
        /// <para>DbType 判定规则：绑定值运行时类型与列声明类型（可空列取底层类型）一致时沿用列 DbType；不一致
        /// （有损类型提升的域外值如 int 列收 3.7、转换链变形的存储形态如 EnumAsString 名称字符串/JSON 文本/转换器产物）
        /// 置 null 交提供程序按值推断。</para>
        /// <para>声明 DbType 描述的是存储列类型，判定必须基于实际绑定的值而非属性域值，
        /// 否则属性域类型与声明类型相同时会把声明 DbType 错绑到变形后的存储值上。</para>
        /// </summary>
        /// <param name="parameterBuilder">参数构建器。</param>
        /// <param name="parameterName">参数名。</param>
        /// <param name="dbValue">数据库域值（转换链产物或框架托管列原样值）。</param>
        /// <returns>构建完成的参数。</returns>
        internal DbParameter CreateParameterForDbValue(IDbParameterBuilder parameterBuilder, string parameterName, object dbValue)
        {
            // null/DBNull 与运行时类型一致的值沿用声明 DbType；变形/域外值交提供程序按值推断
            var useDeclaredDbType = dbValue == null
                || dbValue is DBNull
                || dbValue.GetType() == (UnderlyingType ?? PropertyType);

            return parameterBuilder.CreateParameter(parameterName, dbValue, useDeclaredDbType ? DbType : null);
        }
        #endregion

        #region 列元数据构建器
        /// <summary>
        /// 列元数据构建器，用于在 <see cref="EntityMetadataCache"/> 中构建不可变的元数据实例。
        /// </summary>
        internal sealed class Builder
        {
            public PropertyInfo PropertyInfo { get; set; }
            public string ColumnName { get; set; }
            public bool IsPrimaryKey { get; set; }
            public bool IsIdentity { get; set; }
            public bool IsConcurrencyToken { get; set; }
            public DbNullHandling DbNullHandling { get; set; }
            public object InitialValue { get; set; }
            public DbType? DbType { get; set; }
            public Type ConverterType { get; set; }
            public MethodInfo ConvertFromMethod { get; set; }
            public MethodInfo ConvertToMethod { get; set; }
            public bool EnumAsString { get; set; }
            public bool IsJson { get; set; }

            public ColumnMetadata Build()
            {
                // 获取属性底层类型（处理可空类型）
                var underlyingType = Nullable.GetUnderlyingType(PropertyInfo.PropertyType);

                // 创建转换器实例：无参构造缺失与构造执行异常分别报出带转换器类型上下文的明确异常
                object converterInstance = null;
                if (ConverterType != null)
                {
                    try
                    {
                        converterInstance = Activator.CreateInstance(ConverterType);
                    }
                    catch (MissingMethodException ex)
                    {
                        throw new InvalidOperationException($"转换器类型 '{ConverterType}' 必须提供公共无参构造函数，才能创建转换器实例。", ex);
                    }
                    catch (TargetInvocationException ex)
                    {
                        throw new InvalidOperationException($"转换器类型 '{ConverterType}' 的无参构造函数执行时抛出异常，请检查构造函数实现。", ex.InnerException ?? ex);
                    }
                }

                var metadata = new ColumnMetadata(PropertyInfo, converterInstance)
                {
                    UnderlyingType = underlyingType,
                    ColumnName = ColumnName,
                    IsPrimaryKey = IsPrimaryKey,
                    IsIdentity = IsIdentity,
                    IsConcurrencyToken = IsConcurrencyToken,
                    DbNullHandling = DbNullHandling,
                    InitialValue = InitialValue,
                    DbType = DbType,
                    ConverterType = ConverterType,
                    ConvertFromMethod = ConvertFromMethod,
                    ConvertToMethod = ConvertToMethod,
                    EnumAsString = EnumAsString,
                    IsJson = IsJson,
                };

                // 属性全部初始化完成后固化转换委托（依赖 ConverterInstance 与 ConvertToMethod 已就位）
                metadata.CompileConvertToDelegate();
                return metadata;
            }
        }
        #endregion
    }
}
