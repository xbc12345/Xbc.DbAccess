using Xbc.DbAccess;

/// <summary>
/// 借出连接的持有项：IDbAccess 与 IDbConnectionScope 配对，释放时先归还作用域再释放管理器上下文。
/// </summary>
internal sealed record ScopeEntry(IDbAccess Db, IDbConnectionScope Scope);
