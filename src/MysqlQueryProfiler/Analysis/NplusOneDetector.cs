using MysqlQueryProfiler.Configuration;
using MysqlQueryProfiler.Interception;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Analysis;

public class NplusOneDetector
{
    private readonly QueryProfilerOptions _options;

    public NplusOneDetector(IOptions<QueryProfilerOptions> options)
    {
        _options = options.Value;
    }

    public List<NplusOneGroup> Detect(IReadOnlyCollection<CapturedQuery> queries)
    {
        var groups = queries
            .Where(q => q.NormalizedSql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            .GroupBy(q => q.NormalizedSql)
            .Where(g => g.Count() >= _options.NplusOneMinOccurrences)
            .Select(g => new NplusOneGroup
            {
                NormalizedSql = g.Key,
                Occurrences = g.Count(),
                Queries = g.ToList(),
                CommonStackTracePrefix = FindCommonStackPrefix(g.Select(q => q.StackTrace).ToList())
            })
            .OrderByDescending(g => g.Occurrences)
            .ToList();

        return groups;
    }

    private static string? FindCommonStackPrefix(List<string?> stackTraces)
    {
        var nonNull = stackTraces.Where(s => s is not null).ToList();
        if (nonNull.Count < 2) return nonNull.FirstOrDefault();

        var first = nonNull[0]!;
        var prefixLength = first.Length;

        foreach (var trace in nonNull.Skip(1))
        {
            var len = Math.Min(prefixLength, trace!.Length);
            var commonLen = 0;
            for (var i = 0; i < len; i++)
            {
                if (first[i] != trace[i]) break;
                commonLen = i + 1;
            }
            prefixLength = commonLen;
        }

        return prefixLength > 0 ? first[..prefixLength] : null;
    }
}
