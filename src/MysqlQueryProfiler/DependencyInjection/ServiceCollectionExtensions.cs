using MediatR;
using MysqlQueryProfiler.Analysis;
using MysqlQueryProfiler.Analysis.ScoringRules;
using MysqlQueryProfiler.Authentication;
using MysqlQueryProfiler.Configuration;
using MysqlQueryProfiler.Interception;
using MysqlQueryProfiler.MediatR;
using MysqlQueryProfiler.Profiling;
using MysqlQueryProfiler.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddQueryProfiler<TContext>(
        this IServiceCollection services,
        Action<QueryProfilerOptions>? configure = null)
        where TContext : DbContext
    {
        services.Configure<QueryProfilerOptions>(options =>
        {
            configure?.Invoke(options);
        });

        // Core services
        services.AddSingleton<IProfilingSessionAccessor, ProfilingSessionAccessor>();
        services.AddSingleton<ProfilingDbCommandInterceptor>();

        // Automatically inject the interceptor into the DbContext options
        // so the user doesn't need to modify their DbContext or registration.
        InjectInterceptorIntoDbContext<TContext>(services);

        // Arming service (singleton - shared state across all requests)
        services.AddSingleton<IProfilingArmingService, ProfilingArmingService>();

        // HTTP call tracking (singleton - listens to DiagnosticListener)
        services.AddSingleton<HttpCallTracker>();

        // MediatR integration
        services.AddSingleton<IHandlerDiscoveryService, HandlerDiscoveryService>();
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ProfilingPipelineBehavior<,>));

        // Profiling & Analysis
        services.AddScoped<ExplainAnalyzer>(sp =>
            new ExplainAnalyzer(
                sp.GetRequiredService<TContext>(),
                sp.GetRequiredService<IOptions<QueryProfilerOptions>>()));
        services.AddScoped<IPostExecutionAnalyzer, PostExecutionAnalyzer>();
        services.AddScoped<IQueryProfiler, QueryProfiler>();

        // Analysis
        services.AddSingleton<IQueryEvaluationEngine, QueryEvaluationEngine>();
        services.AddSingleton<IScoringRule, ExecutionTimeScoringRule>();
        services.AddSingleton<IScoringRule, IndexUsageScoringRule>();
        services.AddSingleton<IScoringRule, RowsScanScoringRule>();
        services.AddSingleton<IScoringRule, JoinStrategyScoringRule>();
        services.AddSingleton<IScoringRule, NplusOneDetectionRule>();
        services.AddSingleton<IScoringRule, QueryCostScoringRule>();
        services.AddSingleton<IScoringRule, MemoryAllocationScoringRule>();
        services.AddSingleton<IScoringRule, ExternalIoScoringRule>();
        services.AddSingleton<IScoringRule, SmartQueryAdvisorRule>();
        services.AddSingleton<NplusOneDetector>();

        // Storage
        services.AddSingleton<IProfilingResultStore, InMemoryProfilingResultStore>();

        // Authentication
        services.AddSingleton<ProfilerCookieManager>();
        services.AddDataProtection();

        return services;
    }

    /// <summary>
    /// Wraps the existing DbContextOptions&lt;TContext&gt; registration to add the
    /// ProfilingDbCommandInterceptor automatically, so the host app doesn't need
    /// to modify its DbContext or OnConfiguring.
    /// </summary>
    private static void InjectInterceptorIntoDbContext<TContext>(IServiceCollection services)
        where TContext : DbContext
    {
        // Find the existing DbContextOptions<TContext> descriptor registered by AddDbContext<TContext>()
        var optionsDescriptor = services.FirstOrDefault(d =>
            d.ServiceType == typeof(DbContextOptions<TContext>));

        if (optionsDescriptor?.ImplementationFactory != null)
        {
            // Capture the original factory (registered by EF Core's AddDbContext)
            var originalFactory = optionsDescriptor.ImplementationFactory;

            // Remove the original registration
            services.Remove(optionsDescriptor);

            // Re-register with our interceptor appended
            services.Add(ServiceDescriptor.Describe(
                typeof(DbContextOptions<TContext>),
                sp =>
                {
                    var originalOptions = (DbContextOptions<TContext>)originalFactory(sp);
                    var builder = new DbContextOptionsBuilder<TContext>(originalOptions);
                    builder.AddInterceptors(sp.GetRequiredService<ProfilingDbCommandInterceptor>());
                    return builder.Options;
                },
                optionsDescriptor.Lifetime));
        }
    }
}
