using MysqlQueryProfiler.Analysis;
using MysqlQueryProfiler.Configuration;
using MysqlQueryProfiler.MediatR;
using MysqlQueryProfiler.Profiling;
using MysqlQueryProfiler.Storage;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.Tests.Storage;

public class InMemoryProfilingResultStoreTests
{
    private static ProfilingReport CreateReport(string handlerName = "TestHandler")
    {
        return new ProfilingReport
        {
            HandlerInfo = new HandlerInfo
            {
                HandlerTypeName = handlerName,
                HandlerFullTypeName = $"Namespace.{handlerName}",
                HandlerType = typeof(object),
                RequestType = typeof(object),
                ResponseType = typeof(object),
                RequestTypeName = "TestRequest",
                ResponseTypeName = "TestResponse"
            },
            ExecutionResult = new HandlerExecutionResult
            {
                Success = true,
                ExecutionTime = TimeSpan.FromMilliseconds(100)
            }
        };
    }

    [Fact]
    public void Store_AndRetrieve_Works()
    {
        var store = new InMemoryProfilingResultStore(
            Options.Create(new QueryProfilerOptions { MaxStoredResults = 10 }));

        var report = CreateReport();
        store.Store(report);

        var retrieved = store.GetById(report.Id);
        Assert.NotNull(retrieved);
        Assert.Equal(report.Id, retrieved.Id);
    }

    [Fact]
    public void GetById_NotFound_ReturnsNull()
    {
        var store = new InMemoryProfilingResultStore(
            Options.Create(new QueryProfilerOptions()));

        Assert.Null(store.GetById(Guid.NewGuid()));
    }

    [Fact]
    public void GetRecent_ReturnsInOrder()
    {
        var store = new InMemoryProfilingResultStore(
            Options.Create(new QueryProfilerOptions { MaxStoredResults = 10 }));

        store.Store(CreateReport("Handler1"));
        Thread.Sleep(10);
        store.Store(CreateReport("Handler2"));

        var recent = store.GetRecent(10);
        Assert.Equal(2, recent.Count);
        Assert.Equal("Handler2", recent[0].HandlerName); // Most recent first
    }

    [Fact]
    public void Store_EvictsOldEntries_WhenOverLimit()
    {
        var store = new InMemoryProfilingResultStore(
            Options.Create(new QueryProfilerOptions { MaxStoredResults = 2 }));

        var r1 = CreateReport("Handler1");
        var r2 = CreateReport("Handler2");
        var r3 = CreateReport("Handler3");

        store.Store(r1);
        store.Store(r2);
        store.Store(r3);

        Assert.Null(store.GetById(r1.Id)); // Evicted
        Assert.NotNull(store.GetById(r2.Id));
        Assert.NotNull(store.GetById(r3.Id));
    }

    [Fact]
    public void Clear_RemovesAll()
    {
        var store = new InMemoryProfilingResultStore(
            Options.Create(new QueryProfilerOptions { MaxStoredResults = 10 }));

        store.Store(CreateReport());
        store.Store(CreateReport());

        store.Clear();

        Assert.Empty(store.GetRecent());
    }
}
