using MysqlQueryProfiler.Profiling;

namespace MysqlQueryProfiler.Analysis;

public interface IQueryEvaluationEngine
{
    void Evaluate(ProfiledQuery profiledQuery);
}
