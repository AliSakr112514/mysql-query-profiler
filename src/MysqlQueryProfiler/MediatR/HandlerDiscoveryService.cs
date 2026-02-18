using System.Reflection;
using MediatR;
using MysqlQueryProfiler.Configuration;
using Microsoft.Extensions.Options;

namespace MysqlQueryProfiler.MediatR;

public interface IHandlerDiscoveryService
{
    IReadOnlyList<HandlerInfo> DiscoverHandlers();
    object CreateRequestInstance(Type requestType, Dictionary<string, string>? parameterValues = null);
}

public class HandlerDiscoveryService : IHandlerDiscoveryService
{
    private readonly QueryProfilerOptions _options;
    private List<HandlerInfo>? _cachedHandlers;

    public HandlerDiscoveryService(IOptions<QueryProfilerOptions> options)
    {
        _options = options.Value;
    }

    public IReadOnlyList<HandlerInfo> DiscoverHandlers()
    {
        if (_cachedHandlers is not null)
            return _cachedHandlers;

        var assemblies = _options.AssembliesToScan.Count > 0
            ? _options.AssembliesToScan
            : AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && !a.FullName!.StartsWith("System") && !a.FullName.StartsWith("Microsoft"))
                .ToList();

        var handlers = new List<HandlerInfo>();

        foreach (var assembly in assemblies)
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t is not null).ToArray()!;
            }

            foreach (var type in types)
            {
                if (type.IsAbstract || type.IsInterface) continue;

                var handlerInterfaces = type.GetInterfaces()
                    .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))
                    .ToList();

                foreach (var handlerInterface in handlerInterfaces)
                {
                    var genericArgs = handlerInterface.GetGenericArguments();
                    var requestType = genericArgs[0];
                    var responseType = genericArgs[1];

                    var requestProperties = requestType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                        .Where(p => p.CanWrite)
                        .Select(p => new RequestPropertyInfo
                        {
                            Name = p.Name,
                            TypeName = GetFriendlyTypeName(p.PropertyType),
                            Type = p.PropertyType,
                            IsNullable = IsNullableType(p.PropertyType)
                        })
                        .ToList();

                    handlers.Add(new HandlerInfo
                    {
                        HandlerTypeName = type.Name,
                        HandlerFullTypeName = type.FullName ?? type.Name,
                        HandlerType = type,
                        RequestType = requestType,
                        ResponseType = responseType,
                        RequestTypeName = GetFriendlyTypeName(requestType),
                        ResponseTypeName = GetFriendlyTypeName(responseType),
                        RequestProperties = requestProperties
                    });
                }
            }
        }

        _cachedHandlers = handlers.OrderBy(h => h.HandlerTypeName).ToList();
        return _cachedHandlers;
    }

    public object CreateRequestInstance(Type requestType, Dictionary<string, string>? parameterValues = null)
    {
        var instance = Activator.CreateInstance(requestType)
            ?? throw new InvalidOperationException($"Cannot create instance of {requestType.FullName}");

        if (parameterValues is null || parameterValues.Count == 0)
            return instance;

        foreach (var (propertyName, value) in parameterValues)
        {
            var property = requestType.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
            if (property is null || !property.CanWrite) continue;

            try
            {
                var convertedValue = ConvertValue(value, property.PropertyType);
                property.SetValue(instance, convertedValue);
            }
            catch
            {
                // Skip properties that can't be converted
            }
        }

        return instance;
    }

    private static object? ConvertValue(string value, Type targetType)
    {
        if (string.IsNullOrEmpty(value))
            return targetType.IsValueType ? Activator.CreateInstance(targetType) : null;

        var underlyingType = Nullable.GetUnderlyingType(targetType) ?? targetType;

        if (underlyingType == typeof(Guid))
            return Guid.Parse(value);

        if (underlyingType == typeof(DateTime))
            return DateTime.Parse(value);

        if (underlyingType == typeof(DateTimeOffset))
            return DateTimeOffset.Parse(value);

        if (underlyingType.IsEnum)
            return Enum.Parse(underlyingType, value);

        return Convert.ChangeType(value, underlyingType);
    }

    private static bool IsNullableType(Type type) =>
        !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;

    private static string GetFriendlyTypeName(Type type)
    {
        if (!type.IsGenericType)
            return type.Name;

        var genericName = type.Name[..type.Name.IndexOf('`')];
        var genericArgs = string.Join(", ", type.GetGenericArguments().Select(GetFriendlyTypeName));
        return $"{genericName}<{genericArgs}>";
    }
}
