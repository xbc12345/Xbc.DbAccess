// SQLite 驱动别名垫片：两驱动的类型名不同（SQLiteFactory/SQLiteConnection vs SqliteFactory/SqliteConnection），
// 经别名按目标框架解析统一，业务源码只引用 SqliteFactory/SqliteConnection，不再出现驱动条件编译。
// 说明：MSBuild <Using> 项在 SDK 8.0.x 生成的别名带非法 global:: 前缀，别名垫片以源码文件承载。
#if NETFRAMEWORK
global using SqliteFactory = System.Data.SQLite.SQLiteFactory;
global using SqliteConnection = System.Data.SQLite.SQLiteConnection;
#else
global using SqliteFactory = Microsoft.Data.Sqlite.SqliteFactory;
global using SqliteConnection = Microsoft.Data.Sqlite.SqliteConnection;
global using SqliteConnectionStringBuilder = Microsoft.Data.Sqlite.SqliteConnectionStringBuilder;
#endif
