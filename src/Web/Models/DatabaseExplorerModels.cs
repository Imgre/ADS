namespace Web.Models;

public sealed record DatabaseOverview(
    string LogicalName,
    long FileSizeBytes,
    DateTime? LastWriteUtc,
    string IntegrityStatus,
    long TotalRecords,
    IReadOnlyList<DatabaseTableSummary> Tables);

public sealed record DatabaseTableSummary(
    string Name,
    string Description,
    long RowCount,
    int ColumnCount,
    int PrimaryKeyCount,
    int ForeignKeyCount,
    int IndexCount);

public sealed record DatabaseColumn(
    string Name,
    string DataType,
    bool IsNotNull,
    bool IsPrimaryKey,
    int PrimaryKeyOrder,
    string? DefaultValue);

public sealed record DatabaseForeignKey(
    string FromColumn,
    string ReferencedTable,
    string ToColumn,
    string OnUpdate,
    string OnDelete);

public sealed record DatabaseIndex(
    string Name,
    bool IsUnique,
    string Origin,
    bool IsPartial,
    IReadOnlyList<string> Columns);

public sealed record DatabaseTableDetails(
    string Name,
    string Description,
    IReadOnlyList<DatabaseColumn> Columns,
    IReadOnlyList<DatabaseForeignKey> ForeignKeys,
    IReadOnlyList<DatabaseIndex> Indices);

public sealed record DatabaseTablePage(
    DatabaseTableDetails Details,
    IReadOnlyList<IReadOnlyDictionary<string, string>> Rows,
    long TotalRows,
    int Page,
    int PageSize,
    int TotalPages,
    string? Query,
    string? SortColumn,
    bool SortDescending);

public sealed record DatabaseRecord(
    DatabaseTableDetails Details,
    IReadOnlyDictionary<string, string> Values);
