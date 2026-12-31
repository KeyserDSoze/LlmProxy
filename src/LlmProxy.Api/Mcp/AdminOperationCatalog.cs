using System.Reflection;
using System.Text.Json;
using LlmProxy.Api.Security;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;

namespace LlmProxy.Api.Mcp;

public sealed record AdminOperationInfo(string Method, string Path, string Access, bool NeedsConfirmation,
    string? Effect, string? Query, string? Body);

/// <summary>
/// The administration API as the gateway actually maps it, so the list an agent sees can never drift from the routes.
/// Operations a management key may not call are left out.
/// </summary>
public static class AdminOperationCatalog
{
    public static IReadOnlyList<AdminOperationInfo> Build(IEnumerable<Endpoint> endpoints)
    {
        var result = new List<AdminOperationInfo>();
        foreach (var endpoint in endpoints.OfType<RouteEndpoint>())
        {
            var pattern = endpoint.RoutePattern.RawText ?? "";
            var path = "/" + pattern.Trim('/');
            if (!path.StartsWith("/api/admin/", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
            {
                if (ManagementAccessPolicy.ForbiddenReason(method, pattern) is not null) continue;
                var read = ManagementAccessPolicy.IsRead(method);
                result.Add(new AdminOperationInfo(method, ShownPath(path),
                    read ? ManagementAccessPolicy.Read : ManagementAccessPolicy.Manage,
                    !read && !ManagementAccessPolicy.IsHarmlessWrite(pattern),
                    read || ManagementAccessPolicy.IsHarmlessWrite(pattern) ? null : ManagementAccessPolicy.Effect(method, pattern),
                    Query(endpoint, pattern), Body(endpoint)));
            }
        }
        return result.OrderBy(item => item.Path, StringComparer.Ordinal).ThenBy(item => item.Method, StringComparer.Ordinal).ToArray();
    }

    private static string ShownPath(string path) =>
        System.Text.RegularExpressions.Regex.Replace(path, @"\{(\w+)[^}]*\}", "{$1}");

    private static string? Body(RouteEndpoint endpoint)
    {
        var type = endpoint.Metadata.GetMetadata<IAcceptsMetadata>()?.RequestType;
        if (type is null) return null;
        var fields = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => JsonNamingPolicy.CamelCase.ConvertName(property.Name) + ": " + Describe(property.PropertyType));
        return "{ " + string.Join(", ", fields) + " }";
    }

    private static string? Query(RouteEndpoint endpoint, string pattern)
    {
        var handler = endpoint.Metadata.GetMetadata<MethodInfo>();
        if (handler is null) return null;
        var names = handler.GetParameters()
            .Where(parameter => IsSimple(parameter.ParameterType) && parameter.Name is not null &&
                                !pattern.Contains("{" + parameter.Name, StringComparison.OrdinalIgnoreCase))
            .Select(parameter => parameter.Name + ": " + Describe(parameter.ParameterType)).ToArray();
        return names.Length == 0 ? null : string.Join(", ", names);
    }

    private static bool IsSimple(Type type)
    {
        var actual = Nullable.GetUnderlyingType(type) ?? type;
        return actual.IsPrimitive || actual.IsEnum || actual == typeof(string) || actual == typeof(Guid) ||
               actual == typeof(DateTimeOffset) || actual == typeof(DateTime) || actual == typeof(decimal);
    }

    private static string Describe(Type type)
    {
        var actual = Nullable.GetUnderlyingType(type) ?? type;
        if (actual.IsEnum) return string.Join('|', Enum.GetNames(actual));
        if (actual == typeof(string) || actual == typeof(Guid)) return actual == typeof(Guid) ? "uuid" : "string";
        if (actual == typeof(bool)) return "boolean";
        if (actual.IsPrimitive || actual == typeof(decimal)) return "number";
        if (actual == typeof(DateTimeOffset) || actual == typeof(DateTime)) return "date-time";
        return typeof(System.Collections.IEnumerable).IsAssignableFrom(actual) ? "array" : "object";
    }
}
