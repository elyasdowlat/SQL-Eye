using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace SqlEye.Server;

public sealed class SqlServerReader
{
    private const int MaxRows = 100;
    private const int MaxColumns = 12;
    private const int MaxFilters = 8;
    private const int MaxOutputBytes = 64 * 1024;
    private const int MaxCellCharacters = 500;

    private static readonly HashSet<string> UnsupportedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "binary", "varbinary", "image", "timestamp", "geography", "geometry", "hierarchyid", "sql_variant", "xml"
    };

    private static readonly HashSet<string> TextTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "char", "nchar", "varchar", "nvarchar", "text", "ntext"
    };

    public async Task<IReadOnlyList<TableInfo>> ListTablesAsync(
        string? schema = null,
        string? nameContains = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        ValidateLimit(limit);
        if (nameContains is { Length: > 128 })
        {
            throw new ArgumentException("The name filter must be 128 characters or fewer.", nameof(nameContains));
        }

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        const string sql = """
            SELECT TOP (@limit) s.name AS [Schema], o.name AS [Name],
                   CASE o.type WHEN 'U' THEN 'table' ELSE 'view' END AS [Kind]
            FROM sys.objects AS o
            INNER JOIN sys.schemas AS s ON s.schema_id = o.schema_id
            WHERE o.type IN ('U', 'V')
              AND o.is_ms_shipped = 0
              AND (@schema IS NULL OR s.name = @schema)
              AND (@nameContains IS NULL OR o.name LIKE @nameContains ESCAPE '~')
            ORDER BY s.name, o.name;
            """;

        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
        command.Parameters.Add("@limit", SqlDbType.Int).Value = limit;
        command.Parameters.Add("@schema", SqlDbType.NVarChar, 128).Value = (object?)NormalizeOptional(schema) ?? DBNull.Value;
        command.Parameters.Add("@nameContains", SqlDbType.NVarChar, 258).Value =
            nameContains is null ? DBNull.Value : $"%{EscapeLike(nameContains)}%";

        var result = new List<TableInfo>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new TableInfo(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return result;
    }

    public async Task<IReadOnlyList<ColumnInfo>> DescribeTableAsync(
        string schema,
        string table,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentifier(schema, nameof(schema));
        ValidateIdentifier(table, nameof(table));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        const string sql = """
            SELECT c.name, t.name, c.is_nullable, c.max_length, c.precision, c.scale
            FROM sys.objects AS o
            INNER JOIN sys.schemas AS s ON s.schema_id = o.schema_id
            INNER JOIN sys.columns AS c ON c.object_id = o.object_id
            INNER JOIN sys.types AS t ON t.user_type_id = c.user_type_id
            WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0
              AND s.name = @schema AND o.name = @table
            ORDER BY c.column_id;
            """;

        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
        command.Parameters.Add("@schema", SqlDbType.NVarChar, 128).Value = schema;
        command.Parameters.Add("@table", SqlDbType.NVarChar, 128).Value = table;

        var result = new List<ColumnInfo>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new ColumnInfo(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetBoolean(2),
                reader.GetInt16(3),
                reader.GetByte(4),
                reader.GetByte(5)));
        }

        if (result.Count == 0)
        {
            throw new ArgumentException("The requested table or view was not found or is not visible to this account.");
        }

        return result;
    }

    public async Task<ReadRowsResult> ReadRowsAsync(
        string schema,
        string table,
        IReadOnlyList<string> columns,
        IReadOnlyList<RowFilter>? filters,
        string? orderBy,
        bool descending,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentifier(schema, nameof(schema));
        ValidateIdentifier(table, nameof(table));
        ValidateLimit(limit);
        if (columns is null || columns.Count is < 1 or > MaxColumns)
        {
            throw new ArgumentException($"Specify between 1 and {MaxColumns} columns.");
        }

        if (columns.Any(string.IsNullOrWhiteSpace) || columns.Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Count)
        {
            throw new ArgumentException("Column names must be non-empty and unique.");
        }

        if (filters is { Count: > MaxFilters })
        {
            throw new ArgumentException($"Use at most {MaxFilters} filters.");
        }

        var availableColumns = await DescribeTableAsync(schema, table, cancellationToken);
        var byName = availableColumns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var requested in columns)
        {
            if (!byName.TryGetValue(requested, out var column))
            {
                throw new ArgumentException($"Column '{requested}' is not present in the requested table or view.");
            }

            if (UnsupportedTypes.Contains(column.DataType))
            {
                throw new ArgumentException($"Column '{requested}' has a binary or unsupported data type and cannot be returned.");
            }
        }

        if (!string.IsNullOrWhiteSpace(orderBy) && !byName.ContainsKey(orderBy))
        {
            throw new ArgumentException("The order-by column is not present in the requested table or view.");
        }

        if (!string.IsNullOrWhiteSpace(orderBy) && byName[orderBy].DataType is ("text" or "ntext"))
        {
            throw new ArgumentException("Legacy text and ntext columns cannot be used for ordering.");
        }

        if (filters is not null)
        {
            foreach (var filter in filters)
            {
                if (filter is null || string.IsNullOrWhiteSpace(filter.Column) || filter.Value is null)
                {
                    throw new ArgumentException("Each filter must have a column and a non-null value.");
                }

                if (!byName.TryGetValue(filter.Column, out var column))
                {
                    throw new ArgumentException($"Filter column '{filter.Column}' is not present in the requested table or view.");
                }

                if (UnsupportedTypes.Contains(column.DataType))
                {
                    throw new ArgumentException($"Filter column '{filter.Column}' has an unsupported data type.");
                }

                if (filter.Value.Length > 2000)
                {
                    throw new ArgumentException("Filter values must be 2000 characters or fewer.");
                }

                if (filter.Operator is not ("equals" or "starts_with"))
                {
                    throw new ArgumentException("Filter operator must be 'equals' or 'starts_with'.");
                }

                if (filter.Operator == "starts_with" && !TextTypes.Contains(column.DataType))
                {
                    throw new ArgumentException("The 'starts_with' operator can only be used with text columns.");
                }
            }
        }

        var selectedColumns = string.Join(", ", columns.Select(name =>
        {
            var column = byName[name];
            var quoted = QuoteIdentifier(column.Name);
            return TextTypes.Contains(column.DataType)
                ? $"LEFT(CONVERT(nvarchar(4000), {quoted}), {MaxCellCharacters}) AS {quoted}"
                : quoted;
        }));
        var sql = $"SELECT TOP (@rowLimit) {selectedColumns} FROM {QuoteIdentifier(schema)}.{QuoteIdentifier(table)}";
        var predicates = new List<string>();
        if (filters is not null)
        {
            for (var index = 0; index < filters.Count; index++)
            {
                var filter = filters[index];
                var parameter = $"@filter{index}";
                var column = byName[filter.Column];
                var quotedColumn = QuoteIdentifier(column.Name);
                if (column.DataType is "text" or "ntext")
                {
                    quotedColumn = $"CONVERT(nvarchar(4000), {quotedColumn})";
                }
                predicates.Add(filter.Operator == "starts_with"
                    ? $"{quotedColumn} LIKE {parameter} ESCAPE '~'"
                    : $"{quotedColumn} = {parameter}");
            }
        }

        if (predicates.Count > 0)
        {
            sql += " WHERE " + string.Join(" AND ", predicates);
        }

        if (!string.IsNullOrWhiteSpace(orderBy))
        {
            sql += $" ORDER BY {QuoteIdentifier(byName[orderBy].Name)} {(descending ? "DESC" : "ASC")}";
        }

        sql += ";";

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
        command.Parameters.Add("@rowLimit", SqlDbType.Int).Value = limit + 1;
        if (filters is not null)
        {
            for (var index = 0; index < filters.Count; index++)
            {
                var filter = filters[index];
                var value = filter.Operator == "starts_with"
                    ? $"{EscapeLike(filter.Value)}%"
                    : filter.Value;
                command.Parameters.Add($"@filter{index}", SqlDbType.NVarChar, 4000).Value = value;
            }
        }

        var rows = new List<Dictionary<string, object?>>();
        var hasMore = false;
        await using (var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                if (rows.Count == limit)
                {
                    hasMore = true;
                    break;
                }

                var row = new Dictionary<string, object?>(columns.Count, StringComparer.Ordinal);
                for (var ordinal = 0; ordinal < columns.Count; ordinal++)
                {
                    row[columns[ordinal]] = reader.IsDBNull(ordinal)
                        ? null
                        : SanitizeValue(reader.GetValue(ordinal));
                }

                rows.Add(row);
            }
        }

        var result = new ReadRowsResult(schema, table, columns, rows, hasMore);
        while (rows.Count > 0 && JsonSerializer.SerializeToUtf8Bytes(result).Length > MaxOutputBytes)
        {
            rows.RemoveAt(rows.Count - 1);
            result = result with { Rows = rows, Truncated = true };
        }

        return result;
    }

    private static SqlConnection CreateConnection()
    {
        var configured = Environment.GetEnvironmentVariable("SQL_EYE_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new InvalidOperationException(
                "SQL_EYE_CONNECTION_STRING is not configured. Set it in the local environment using a SQL Server account with SELECT-only access.");
        }

        var builder = new SqlConnectionStringBuilder(configured)
        {
            ApplicationName = "SQL-Eye MCP",
            ConnectTimeout = 5,
            Encrypt = true,
            TrustServerCertificate = false,
            PersistSecurityInfo = false,
            ApplicationIntent = ApplicationIntent.ReadOnly
        };

        return new SqlConnection(builder.ConnectionString);
    }

    private static object? SanitizeValue(object value)
    {
        if (value is byte[])
        {
            return "[binary value omitted]";
        }

        if (value is string text && text.Length > MaxCellCharacters)
        {
            return text[..MaxCellCharacters] + "… [truncated]";
        }

        if (value is DateTime dateTime)
        {
            return dateTime.ToString("O", CultureInfo.InvariantCulture);
        }

        if (value is DateTimeOffset dateTimeOffset)
        {
            return dateTimeOffset.ToString("O", CultureInfo.InvariantCulture);
        }

        if (value is Guid guid)
        {
            return guid.ToString("D");
        }

        if (value is DBNull)
        {
            return null;
        }

        if (value.GetType().IsPrimitive || value is decimal)
        {
            return value;
        }

        var converted = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        return converted.Length > MaxCellCharacters
            ? converted[..MaxCellCharacters] + "… [truncated]"
            : converted;
    }

    private static string QuoteIdentifier(string identifier) => $"[{identifier.Replace("]", "]]", StringComparison.Ordinal)}]";

    private static string EscapeLike(string value) => value
        .Replace("~", "~~", StringComparison.Ordinal)
        .Replace("%", "~%", StringComparison.Ordinal)
        .Replace("_", "~_", StringComparison.Ordinal)
        .Replace("[", "~[", StringComparison.Ordinal);

    private static string? NormalizeOptional(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        ValidateIdentifier(value, nameof(value));
        return value;
    }

    private static void ValidateIdentifier(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 || value.Contains('\0'))
        {
            throw new ArgumentException("Schema, table, and column names must be valid SQL Server identifiers.", parameterName);
        }
    }

    private static void ValidateLimit(int limit)
    {
        if (limit is < 1 or > MaxRows)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), $"Limit must be between 1 and {MaxRows}.");
        }
    }
}

public sealed record TableInfo(string Schema, string Name, string Kind);
public sealed record ColumnInfo(string Name, string DataType, bool Nullable, short MaxLength, byte Precision, byte Scale);
public sealed record RowFilter(string Column, string Operator, string Value);
public sealed record ReadRowsResult(string Schema, string Table, IReadOnlyList<string> Columns, IReadOnlyList<Dictionary<string, object?>> Rows, bool Truncated);
