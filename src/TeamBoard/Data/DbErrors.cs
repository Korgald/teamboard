using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace TeamBoard.Data;

public static class DbErrors
{
    // 2067 = SQLITE_CONSTRAINT_UNIQUE, 1555 = SQLITE_CONSTRAINT_PRIMARYKEY
    public static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 or 1555 };
}
