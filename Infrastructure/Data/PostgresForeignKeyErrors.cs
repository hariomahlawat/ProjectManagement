using Npgsql;

namespace ProjectManagement.Infrastructure.Data;

/// <summary>
/// How PostgreSQL refuses to delete a row that other rows still point at. Up to version 17 every
/// foreign key reports 23503 (foreign_key_violation). From version 18 a key declared ON DELETE
/// RESTRICT reports 23001 (restrict_violation) instead, and the others still report 23503.
/// Saving a row whose parent is missing reports 23503 on every version.
/// </summary>
public static class PostgresForeignKeyErrors
{
    /// <summary>True when a delete was refused because the row is still referenced.</summary>
    public static bool IsStillReferenced(string? sqlState) =>
        sqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation;
}
