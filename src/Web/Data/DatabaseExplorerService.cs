using System.Globalization;
using Microsoft.Data.Sqlite;
using Web.Models;

namespace Web.Data;

/// <summary>
/// Read-only access to the explicitly allow-listed business tables of the dispatch database.
/// User input is never accepted as an SQL statement or interpolated as an identifier.
/// </summary>
public sealed class DatabaseExplorerService(SqliteConnectionFactory factory)
{
    private const int DefaultPageSize = 25;
    private const int MaximumPageSize = 100;
    private const int MaximumSearchLength = 100;
    private const int MaximumCellLength = 500;

    private static readonly (string Name, string Description)[] AllowedTables =
    [
        ("Districts", "Районы обслуживания"),
        ("AmbulanceCrews", "Бригады скорой помощи"),
        ("Calls", "Зарегистрированные вызовы"),
        ("CallAssignments", "История назначений бригад"),
        ("DistrictTravelTimes", "Оценочное время перемещения между районами"),
        ("ForecastRuns", "Запуски прогнозирования"),
        ("ForecastDetails", "Почасовая детализация прогнозов"),
        ("OptimizationRuns", "Запуски оптимизации"),
        ("OptimizationResults", "Результаты распределения бригад")
    ];

    public DatabaseOverview GetOverview()
    {
        var databasePath = factory.GetDatabasePath();
        if (!File.Exists(databasePath))
            throw new FileNotFoundException("Файл базы данных не найден.");

        using var database = factory.OpenReadOnly();
        var tables = GetTableSummaries(database);
        var integrityStatus = database.Query("PRAGMA quick_check", row => row.GetString(0)).FirstOrDefault() ?? "unknown";
        var fileInfo = new FileInfo(databasePath);

        return new DatabaseOverview(
            "dispatch.db",
            fileInfo.Length,
            fileInfo.LastWriteTimeUtc,
            integrityStatus,
            tables.Sum(table => table.RowCount),
            tables);
    }

    public IReadOnlyList<DatabaseTableSummary> GetTables()
    {
        using var database = factory.OpenReadOnly();
        return GetTableSummaries(database);
    }

    public DatabaseExplorerPage GetExplorerPage()
    {
        using var database = factory.OpenReadOnly();
        var tables = GetTableSummaries(database);
        var allowedNames = tables.Select(table => table.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var details = tables.ToDictionary(
            table => table.Name,
            table => GetTableDetails(database, table.Name, table.Description),
            StringComparer.OrdinalIgnoreCase);

        var nodes = tables.Select(table => new DatabaseGraphNode(
            table.Name,
            table.Description,
            table.RowCount,
            table.ColumnCount,
            details[table.Name].Columns
                .Where(column => column.IsPrimaryKey)
                .OrderBy(column => column.PrimaryKeyOrder)
                .Select(column => column.Name)
                .ToArray()))
            .ToArray();

        // Group multiple foreign keys between the same pair of tables into one visual edge.
        // This keeps the graph readable while preserving every FK column in the detail panel.
        var edges = tables
            .SelectMany(table => details[table.Name].ForeignKeys
                .Where(foreignKey => allowedNames.Contains(foreignKey.ReferencedTable))
                .GroupBy(foreignKey => foreignKey.ReferencedTable, StringComparer.OrdinalIgnoreCase)
                .Select(group => new DatabaseGraphEdge(
                    table.Name,
                    group.Key,
                    group.Select(foreignKey => new DatabaseGraphColumnReference(
                        foreignKey.FromColumn,
                        foreignKey.ToColumn,
                        foreignKey.OnUpdate,
                        foreignKey.OnDelete)).ToArray())))
            .OrderBy(edge => edge.SourceTable, StringComparer.OrdinalIgnoreCase)
            .ThenBy(edge => edge.TargetTable, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new DatabaseExplorerPage(tables, new DatabaseRelationshipGraph(nodes, edges));
    }

    public DatabaseTablePage GetTablePage(
        string tableName,
        int page = 1,
        string? query = null,
        string? sortColumn = null,
        bool sortDescending = false,
        int pageSize = DefaultPageSize)
    {
        var definition = AllowedTables.FirstOrDefault(table =>
            string.Equals(table.Name, tableName, StringComparison.OrdinalIgnoreCase));
        if (definition.Name is null)
            throw new KeyNotFoundException("Таблица не входит в список доступных для просмотра.");

        pageSize = Math.Clamp(pageSize, 1, MaximumPageSize);
        page = Math.Clamp(page, 1, 1_000_000);
        query = NormalizeSearch(query);

        using var database = factory.OpenReadOnly();
        var details = GetTableDetails(database, definition.Name, definition.Description);
        if (details.Columns.Count == 0)
            throw new InvalidOperationException("Не удалось прочитать структуру выбранной таблицы.");

        var selectedSort = details.Columns.FirstOrDefault(column =>
            string.Equals(column.Name, sortColumn, StringComparison.OrdinalIgnoreCase))?.Name;
        selectedSort ??= details.Columns.FirstOrDefault(column => column.IsPrimaryKey)?.Name
                         ?? details.Columns[0].Name;

        var whereClause = BuildSearchClause(details.Columns, query);
        var countSql = $"SELECT COUNT(*) FROM {QuoteIdentifier(definition.Name)}{whereClause}";
        using var countCommand = database.Command(countSql);
        AddSearchParameter(countCommand, query);
        var totalRows = Convert.ToInt64(countCommand.ExecuteScalar(), CultureInfo.InvariantCulture);
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalRows / (double)pageSize));
        page = Math.Min(page, totalPages);
        var offset = (page - 1) * pageSize;

        var order = sortDescending ? "DESC" : "ASC";
        var dataSql = $"SELECT {string.Join(", ", details.Columns.Select(column => QuoteIdentifier(column.Name)))} " +
                      $"FROM {QuoteIdentifier(definition.Name)}{whereClause} " +
                      $"ORDER BY {QuoteIdentifier(selectedSort)} {order} LIMIT $limit OFFSET $offset";
        using var dataCommand = database.Command(dataSql);
        AddSearchParameter(dataCommand, query);
        dataCommand.Parameters.AddWithValue("$limit", pageSize);
        dataCommand.Parameters.AddWithValue("$offset", offset);

        using var reader = dataCommand.ExecuteReader();
        var rows = new List<IReadOnlyDictionary<string, string>>();
        while (reader.Read())
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < details.Columns.Count; index++)
                values[details.Columns[index].Name] = FormatValue(reader.GetValue(index));
            rows.Add(values);
        }

        return new DatabaseTablePage(details, rows, totalRows, page, pageSize, totalPages,
            query, selectedSort, sortDescending);
    }

    public DatabaseRecord? GetRecord(string tableName, IReadOnlyDictionary<string, string?> keyValues)
    {
        var definition = AllowedTables.FirstOrDefault(table =>
            string.Equals(table.Name, tableName, StringComparison.OrdinalIgnoreCase));
        if (definition.Name is null)
            throw new KeyNotFoundException("Таблица не входит в список доступных для просмотра.");

        using var database = factory.OpenReadOnly();
        var details = GetTableDetails(database, definition.Name, definition.Description);
        var primaryKeys = details.Columns
            .Where(column => column.IsPrimaryKey)
            .OrderBy(column => column.PrimaryKeyOrder)
            .ToArray();

        if (primaryKeys.Length == 0 || keyValues.Count != primaryKeys.Length ||
            primaryKeys.Any(column => !keyValues.TryGetValue(column.Name, out var value) ||
                                      string.IsNullOrEmpty(value) || value.Length > 128))
        {
            throw new KeyNotFoundException("Не удалось определить ключ выбранной записи.");
        }

        var predicates = primaryKeys.Select((column, index) =>
            $"{QuoteIdentifier(column.Name)} = $key{index}");
        var sql = $"SELECT {string.Join(", ", details.Columns.Select(column => QuoteIdentifier(column.Name)))} " +
                  $"FROM {QuoteIdentifier(definition.Name)} WHERE {string.Join(" AND ", predicates)} LIMIT 1";
        using var command = database.Command(sql);
        for (var index = 0; index < primaryKeys.Length; index++)
            command.Parameters.AddWithValue($"$key{index}", keyValues[primaryKeys[index].Name]!);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < details.Columns.Count; index++)
            values[details.Columns[index].Name] = FormatValue(reader.GetValue(index));

        return new DatabaseRecord(details, values);
    }

    private IReadOnlyList<DatabaseTableSummary> GetTableSummaries(SqliteConnection database)
    {
        var result = new List<DatabaseTableSummary>(AllowedTables.Length);
        foreach (var table in AllowedTables)
        {
            using var exists = database.Command(
                "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1");
            exists.Parameters.AddWithValue("$name", table.Name);
            if (exists.ExecuteScalar() is null)
                continue;

            var details = GetTableDetails(database, table.Name, table.Description);
            using var count = database.Command($"SELECT COUNT(*) FROM {QuoteIdentifier(table.Name)}");
            var rows = Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture);
            result.Add(new DatabaseTableSummary(
                table.Name,
                table.Description,
                rows,
                details.Columns.Count,
                details.Columns.Count(column => column.IsPrimaryKey),
                details.ForeignKeys.Count,
                details.Indices.Count));
        }

        return result;
    }

    private static DatabaseTableDetails GetTableDetails(SqliteConnection database, string tableName, string description)
    {
        var columns = new List<DatabaseColumn>();
        using (var columnsCommand = database.Command($"PRAGMA table_info({QuoteIdentifier(tableName)})"))
        using (var columnsReader = columnsCommand.ExecuteReader())
        {
            while (columnsReader.Read())
            {
                columns.Add(new DatabaseColumn(
                    columnsReader.GetString(1),
                    columnsReader.IsDBNull(2) ? "" : columnsReader.GetString(2),
                    columnsReader.GetInt32(3) != 0,
                    columnsReader.GetInt32(5) != 0,
                    columnsReader.GetInt32(5),
                    columnsReader.IsDBNull(4) ? null : Convert.ToString(columnsReader.GetValue(4), CultureInfo.InvariantCulture)));
            }
        }

        var foreignKeys = new List<DatabaseForeignKey>();
        using (var foreignKeysCommand = database.Command($"PRAGMA foreign_key_list({QuoteIdentifier(tableName)})"))
        using (var foreignKeysReader = foreignKeysCommand.ExecuteReader())
        {
            while (foreignKeysReader.Read())
            {
                foreignKeys.Add(new DatabaseForeignKey(
                    foreignKeysReader.GetString(3),
                    foreignKeysReader.GetString(2),
                    foreignKeysReader.GetString(4),
                    foreignKeysReader.GetString(5),
                    foreignKeysReader.GetString(6)));
            }
        }

        var indexDefinitions = new List<(string Name, bool IsUnique, string Origin, bool IsPartial)>();
        using (var indicesCommand = database.Command($"PRAGMA index_list({QuoteIdentifier(tableName)})"))
        using (var indicesReader = indicesCommand.ExecuteReader())
        {
            while (indicesReader.Read())
            {
                indexDefinitions.Add((
                    indicesReader.GetString(1),
                    indicesReader.GetInt32(2) != 0,
                    indicesReader.IsDBNull(3) ? "" : indicesReader.GetString(3),
                    indicesReader.FieldCount > 4 && !indicesReader.IsDBNull(4) && indicesReader.GetInt32(4) != 0));
            }
        }

        var indices = new List<DatabaseIndex>(indexDefinitions.Count);
        foreach (var definition in indexDefinitions)
        {
            var indexColumns = database.Query(
                $"PRAGMA index_info({QuoteIdentifier(definition.Name)})",
                row => row.IsDBNull(2) ? "" : row.GetString(2))
                .Where(column => column.Length > 0)
                .ToArray();
            indices.Add(new DatabaseIndex(
                definition.Name, definition.IsUnique, definition.Origin, definition.IsPartial, indexColumns));
        }

        return new DatabaseTableDetails(tableName, description, columns, foreignKeys, indices);
    }

    private static string BuildSearchClause(IReadOnlyList<DatabaseColumn> columns, string? query)
    {
        if (string.IsNullOrEmpty(query))
            return "";

        var predicates = columns.Select(column =>
            $"CAST({QuoteIdentifier(column.Name)} AS TEXT) LIKE $search ESCAPE '\\'");
        return " WHERE " + string.Join(" OR ", predicates);
    }

    private static void AddSearchParameter(SqliteCommand command, string? query)
    {
        if (string.IsNullOrEmpty(query))
            return;

        var escaped = query.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
        command.Parameters.AddWithValue("$search", $"%{escaped}%");
    }

    private static string? NormalizeSearch(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return null;

        var trimmed = query.Trim();
        return trimmed.Length > MaximumSearchLength ? trimmed[..MaximumSearchLength] : trimmed;
    }

    private static string QuoteIdentifier(string identifier) =>
        string.Concat("\"", identifier.Replace("\"", "\"\"", StringComparison.Ordinal), "\"");

    private static string FormatValue(object value)
    {
        if (value is DBNull)
            return "NULL";
        if (value is byte[] bytes)
            return $"[BLOB: {bytes.Length} bytes]";

        var text = value switch
        {
            DateTime dateTime => dateTime.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("O", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? ""
        };

        return text.Length <= MaximumCellLength ? text : text[..MaximumCellLength] + "…";
    }
}
