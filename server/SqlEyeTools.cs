using System.ComponentModel;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using ModelContextProtocol.Server;

namespace SqlEye.Server;

[McpServerToolType]
public sealed class SqlEyeTools(SqlServerReader reader)
{
    [McpServerTool, Description("Lists visible user tables and views. Returns names only; it does not read row data.")]
    public async Task<string> ListTables(
        [Description("Optional exact schema name, such as dbo.")] string? schema = null,
        [Description("Optional substring to filter table or view names.")] string? nameContains = null,
        [Description("Maximum number of names to return (1-100). Defaults to 100.")] int limit = 100,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var tables = await reader.ListTablesAsync(schema, nameContains, limit, cancellationToken);
            return JsonSerializer.Serialize(tables);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return SafeError(exception);
        }
    }

    [McpServerTool, Description("Shows column names and types for one visible SQL Server table or view. Does not read data rows.")]
    public async Task<string> DescribeTable(
        [Description("Exact schema name, such as dbo.")] string schema,
        [Description("Exact table or view name returned by list_tables.")] string table,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var columns = await reader.DescribeTableAsync(schema, table, cancellationToken);
            return JsonSerializer.Serialize(columns);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return SafeError(exception);
        }
    }

    [McpServerTool, Description("Reads selected columns from one visible SQL Server table or view. Generates a single bounded SELECT; accepts no raw SQL. Limit is 1-100 rows.")]
    public async Task<string> ReadTableRows(
        [Description("Exact schema name, such as dbo.")] string schema,
        [Description("Exact table or view name returned by list_tables.")] string table,
        [Description("Explicit list of 1-12 column names to return. Wildcards are not supported.")] string[] columns,
        [Description("Optional AND-combined filters. Operators are equals or starts_with; values are parameters.")] RowFilter[]? filters = null,
        [Description("Optional exact column name to order by.")] string? orderBy = null,
        [Description("Set true to sort descending. Defaults to false.")] bool descending = false,
        [Description("Maximum number of rows to return (1-100). Defaults to 25.")] int limit = 25,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await reader.ReadRowsAsync(schema, table, columns, filters, orderBy, descending, limit, cancellationToken);
            return JsonSerializer.Serialize(result);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return SafeError(exception);
        }
    }

    private static string SafeError(Exception exception) => exception switch
    {
        OperationCanceledException => "The request was cancelled.",
        ArgumentOutOfRangeException => exception.Message,
        ArgumentException => exception.Message,
        InvalidOperationException => exception.Message,
        SqlException sqlException =>
            $"Database request failed (SQL error {sqlException.Number}). Check that the server is reachable and the configured account has the required read access.",
        _ => "Database request failed. Check the local SQL-Eye setup; sensitive connection details were not returned."
    };
}
