namespace MysqlQueryProfiler.MediatR;

public class HandlerInfo
{
    public required string HandlerTypeName { get; init; }
    public required string HandlerFullTypeName { get; init; }
    public required Type HandlerType { get; init; }
    public required Type RequestType { get; init; }
    public required Type ResponseType { get; init; }
    public required string RequestTypeName { get; init; }
    public required string ResponseTypeName { get; init; }

    /// <summary>
    /// Properties of the request type that can be filled in the UI.
    /// </summary>
    public List<RequestPropertyInfo> RequestProperties { get; init; } = new();
}

public class RequestPropertyInfo
{
    public required string Name { get; init; }
    public required string TypeName { get; init; }
    public required Type Type { get; init; }
    public bool IsNullable { get; init; }
}
