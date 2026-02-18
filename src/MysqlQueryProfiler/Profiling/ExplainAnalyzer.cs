using System.Data;
using System.Data.Common;
using MysqlQueryProfiler.Configuration;
using MysqlQueryProfiler.Interception;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Profiling;

public class ExplainAnalyzer
{
    private readonly DbContext _dbContext;
    private readonly QueryProfilerOptions _options;

    public ExplainAnalyzer(DbContext dbContext, IOptions<QueryProfilerOptions> options)
    {
        _dbContext = dbContext;
        _options = options.Value;
    }

    public async Task<ExplainResult?> AnalyzeAsync(CapturedQuery query, CancellationToken cancellationToken = default)
    {
        var sql = query.Sql.Trim();

        // Only run EXPLAIN on SELECT statements
        if (!sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            return null;

        var explainSql = _options.EnableExplainAnalyze
            ? $"EXPLAIN ANALYZE FORMAT=JSON {sql}"
            : $"EXPLAIN FORMAT=JSON {sql}";

        try
        {
            var connection = _dbContext.Database.GetDbConnection();
            if (connection.State != ConnectionState.Open)
                await connection.OpenAsync(cancellationToken);

            using var command = connection.CreateCommand();
            command.CommandText = explainSql;

            // Copy parameters from original query
            foreach (var (name, value) in query.Parameters)
            {
                var param = command.CreateParameter();
                param.ParameterName = name;
                param.Value = value ?? DBNull.Value;
                command.Parameters.Add(param);
            }

            using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var json = reader.GetString(0);
                return ExplainResultParser.Parse(json);
            }
        }
        catch
        {
            // EXPLAIN can fail for various reasons (parameterized queries, etc.)
            // Return null to indicate analysis was not possible
        }

        return null;
    }
}
