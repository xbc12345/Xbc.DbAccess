# 实体导航关系

本文档介绍如何声明和使用实体导航关系：1:1 引用、1:N 集合、多对多（中间表组合）、自引用树、共享主键 1:1，以及 `Include` 与查询链点（Distinct / 分页窗口）的组合。

## 目录

1. [概述](#1-概述)
2. [声明导航关系](#2-声明导航关系)
3. [读侧：Include 装配](#3-读侧include-装配)
4. [写侧：外键同步与关联行维护](#4-写侧外键同步与关联行维护)
5. [多对多（中间表组合）](#5-多对多中间表组合)
6. [自引用树](#6-自引用树)
7. [共享主键 1:1](#7-共享主键-11)
8. [Distinct / 分页窗口 + Include](#8-distinct--分页窗口--include)
9. [语义边界与注意事项](#9-语义边界与注意事项)
10. [完整示例](#10-完整示例)

## 1. 概述

导航属性以声明方式表达实体间的关联，查询侧经 `Include`/`ThenInclude` 自动装配（分裂查询，不改写主 SQL）。

| 形态 | 声明方式 | 装配方向 |
|------|----------|----------|
| 1:N 集合 | `List<T>` 属性 + `[Navigation(OtherKey = "...")]` | 本方主键 ↔ 对方外键 |
| 1:1 引用 | 实体属性 + `[Navigation]`（约定）或 `[Navigation(ThisKey, OtherKey)]`（显式） | 本方外键 ↔ 对方主键 |
| 多对多 | 无原生形态，经中间表实体组合（两端 1:N + 中间表两端 1:1） | `Include().ThenInclude()` 两跳 |
| 自引用树 | 同一实体同时挂集合与引用 | 逐层装配 / 祖先回溯 |
| 共享主键 1:1 | 显式 `[Navigation(ThisKey = 主键, OtherKey = 主键)]` | 主键同值匹配 |

键声明规则：能按约定推断（1:N 对方外键为 `{本方实体名}Id`、1:1 本方外键为 `{导航属性名}Id`）时可不写键；不符合约定或自引用场景必须显式指定。两端键列禁配 `EnumAsString`、`IsJson`、列级转换器与并发令牌，配置错误在元数据构建期即抛出。

## 2. 声明导航关系

```csharp
// 1:N 集合导航：本方主键 OrderId ↔ 明细外键 OrderId（约定推断 "OrderId" 不符时显式指定 OtherKey）
[Table("Orders")]
public class Order
{
    [PrimaryKey(IsIdentity = true)]
    public int OrderId { get; set; }

    [Navigation(OtherKey = "OrderId")]
    public List<OrderItem> Items { get; set; }
}

// 1:1 引用导航：本方外键 CustomerId → 对方主键 CustomerId（约定推断 "{导航属性名}Id" 命中即可省略键）
[Table("OrderItems")]
public class OrderItem
{
    public int CustomerId { get; set; }

    [Navigation]
    public Customer Customer { get; set; }
}
```

## 3. 读侧：Include 装配

`Include` 使用分裂查询：先执行用户 SQL 获取根实体，再按根主键 IN 查对方表装配，不改写主 SQL；可多次调用包含多个导航，`ThenInclude` 在上一跳基础上继续下钻。

```csharp
// 订单 + 明细一次装配
var orders = await db.FromSql<Order>("SELECT * FROM Orders")
    .Include(o => o.Items)
    .ToListAsync();

// 多对多两跳：用户 → List<UserRole> → Role
var members = await db.FromSql<AppUser>("SELECT * FROM Members")
    .Include(u => u.UserRoles)
    .ThenInclude(ur => ur.Role)
    .ToListAsync();

// 祖先链回溯：Include(Parent).ThenInclude(p => p.Parent)
var menus = await db.FromSql<MenuNode>("SELECT * FROM MenuNodes")
    .Include(n => n.Parent)
    .ThenInclude(p => p.Parent)
    .ToListAsync();
```

多次分裂查询之间不共享事务，如需多跳数据一致请自行在查询前开启事务。

## 4. 写侧：外键同步与关联行维护

Insert/Update/Delete 仅操作主实体本身，导航属性数据由业务显式管理：

- 1:N 集合已赋值时，插入/更新后会同步对方实体的外键列（默认值回填本方主键值，已有值以对方外键为准）；**对方实体的入库仍由调用方负责**；
- 删除不级联：子记录被引用时删除失败，需先删子记录；
- 多对多关联行的插入/删除经中间表的 `IEntitySet` 显式维护。

```csharp
// 主从落库：主表插入回填明细外键，明细随同一事务入库
using (var transaction = await db.BeginTransactionAsync())
{
    var order = new Order
    {
        OrderNo = "SO-900",
        Items = new List<OrderItem> { new OrderItem { ProductName = "键盘", Price = 199 } }
    };
    await db.Set<Order>().InsertAsync(order);          // 自增回填 + 明细 OrderId 回填
    await db.Set<OrderItem>().InsertRangeAsync(order.Items); // 明细入库
    transaction.Commit();
}
```

## 5. 多对多（中间表组合）

框架无原生多对多形态，经中间表实体组合即可完整支持：

```csharp
[Table("Members")]
public class AppUser
{
    [PrimaryKey(IsIdentity = true)]
    public int UserId { get; set; }
    public string UserName { get; set; }

    [Navigation(OtherKey = "UserId")]
    public List<AppUserRole> UserRoles { get; set; }
}

[Table("UserRoles")]
public class AppUserRole
{
    public int UserId { get; set; }
    public int RoleId { get; set; }

    [Navigation]
    public AppRole Role { get; set; }

    [Navigation]
    public AppUser User { get; set; }
}
```

- 读侧两端均可装配（用户→角色、角色→用户）；
- 写侧可借助父实体插入的外键回填：中间表对象只填 `RoleId`，`InsertAsync(user)` 自动回填 `UserId`，再 `InsertRangeAsync` 入库；
- 撤销授权即条件删除中间表行：`DeleteAsync(ur => ur.UserId == 1 && ur.RoleId == 2)`；
- 跳过中间表直接声明 `List<AppRole>` 会在元数据构建期抛出清晰配置错误（对方实体无对应外键），不会静默装配出错误结果。

## 6. 自引用树

同一实体同时挂子节点集合与父节点引用（两端键均须显式指定）：

```csharp
[Table("MenuNodes")]
public class MenuNode
{
    [PrimaryKey(IsIdentity = true)]
    public int MenuId { get; set; }
    public int? ParentMenuId { get; set; }
    public string MenuName { get; set; }

    [Navigation(OtherKey = "ParentMenuId")]
    public List<MenuNode> Children { get; set; }

    [Navigation(ThisKey = "ParentMenuId", OtherKey = "MenuId")]
    public MenuNode Parent { get; set; }
}
```

`Include(n => n.Children)` 装配直接子节点（根节点外键为 null 不参与装配）；`Include(n => n.Parent).ThenInclude(p => p.Parent)` 逐级回溯祖先链。

## 7. 共享主键 1:1

主键即外键的拆表场景（主单/体表同值主键），必须显式指定两端键——显式 `ThisKey` 命中本方主键即为共享主键意图信号，元数据构建放行：

```csharp
[Table("OrderHeads")]
public class OrderHead
{
    [PrimaryKey(IsIdentity = true)]
    public int HeadId { get; set; }

    [Navigation(ThisKey = "HeadId", OtherKey = "HeadId")]
    public OrderBody Body { get; set; }
}

[Table("OrderBodies")]
public class OrderBody
{
    [PrimaryKey]// 与主单主键同值，非自增
    public int HeadId { get; set; }

    [Navigation(ThisKey = "HeadId", OtherKey = "HeadId")]
    public OrderHead Head { get; set; }
}
```

## 8. Distinct / 分页窗口 + Include

`Distinct`、`OrderBy`/`Skip`/`Take` 与 `Include` 可任意顺序混用：先去重/窗口截取主查询结果，再按结果行装配导航。

```csharp
// JOIN 查询根行重复：先按全部结果列去重、后按去重键装配明细
var orders = await db.FromSql<Order>(
        "SELECT o.* FROM Orders o INNER JOIN OrderItems i ON i.OrderId = o.OrderId")
    .Distinct()
    .Include(o => o.Items)
    .ToListAsync();

// 分页列表带子对象
var page = await db.FromSql<Order>("SELECT * FROM Orders")
    .OrderBy(o => o.OrderId)
    .Skip(1)
    .Take(2)
    .Include(o => o.Items)
    .ToListAsync();
```

## 9. 语义边界与注意事项

- 无匹配对方行的 1:N 装配为**空列表（非 null）**，1:1 保持 `null`；
- 装配不做跨跳身份解析：根实体与导航回引中同一数据库行是**不同对象实例**（如 `Order → Body → Head` 的回引 Head 与根 Head），对象比较须按键值；同一跳内引用同一行的多条装配记录共享同一实例；
- 键值按 .NET 装箱值相等匹配：string 键注意数据库排序规则大小写差异，数值键两端属性须同类型宽度（int 与 long 装箱值不相等）；
- 导航键列禁配 `EnumAsString`、`IsJson`、列级转换器与并发令牌，元数据构建期抛出；
- 撤销授权/删除明细使用条件删除 `DeleteAsync(predicate)`；无主键的极简中间表（仅两个外键列）只支持条件删除，按主键删除/更新需中间表自带主键。

## 10. 完整示例

可运行示例工程：[examples/13_EntityNavigation](examples/13_EntityNavigation/Program.cs)（SQLite 单库自包含）。

```bash
dotnet run --project guides/examples/13_EntityNavigation
```

示例覆盖：1:N/1:1 基础装配、多对多（读/写/撤销/直连报错）、自引用树（正向/祖先链）、共享主键 1:1、Distinct 与分页窗口 + Include、主从单据全流程剧本（事务落库/改单/撤销/回滚）。
