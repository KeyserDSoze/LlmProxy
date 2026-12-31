using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LlmProxy.Api.Security;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Routing;

namespace LlmProxy.Api.Mcp;

/// <summary>Where the gateway reaches itself, so a tool call goes through the same checks as any other request.</summary>
public sealed class McpLoopback(IServer server, IConfiguration configuration)
{
    public const string ClientName = "mcp-loopback";

    public Uri BaseAddress()
    {
        if (configuration["Mcp:LoopbackBaseAddress"] is { Length: > 0 } configured) return new Uri(configured);
        var listening = server.Features.Get<IServerAddressesFeature>()?.Addresses
            .Where(address => address.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            .Select(BindingAddress.Parse).FirstOrDefault();
        return new Uri("http://127.0.0.1:" + (listening?.Port ?? 8080));
    }
}

/// <summary>
/// A small, stateless Model Context Protocol server (Streamable HTTP, JSON answers). Its tools call the administration
/// API with the caller's own management key, so MCP can never do more than the API allows that key.
/// </summary>
public static class McpEndpoints
{
    private static readonly string[] Versions = ["2025-11-25", "2025-06-18", "2025-03-26"];
    private const int MaximumResultCharacters = 120_000;

    public static IEndpointRouteBuilder MapMcpEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/mcp", (Delegate)HandleAsync);
        // No server-initiated messages and no sessions.
        endpoints.MapMethods("/mcp", ["GET", "DELETE"], () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed));
        return endpoints;
    }

    private static async Task<IResult> HandleAsync(HttpContext context)
    {
        JsonNode? message;
        try { message = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted); }
        catch (JsonException) { return Error(null, -32700, "Parse error"); }
        if (message is not JsonObject request || request["method"] is not JsonValue methodNode ||
            !methodNode.TryGetValue<string>(out var method))
            return Error(null, -32600, "Invalid request");
        // Notifications carry no id and expect no answer.
        if (request["id"] is not { } id) return Results.StatusCode(StatusCodes.Status202Accepted);

        var parameters = request["params"] as JsonObject ?? [];
        var canManage = ManagementKeyMiddleware.Access(context) == ManagementAccessPolicy.Manage;
        switch (method)
        {
            case "initialize":
                var asked = Text(parameters, "protocolVersion");
                return Result(id, new JsonObject
                {
                    ["protocolVersion"] = asked is not null && Versions.Contains(asked) ? asked : Versions[0],
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "llmproxy", ["version"] = "1" },
                    ["instructions"] = Instructions
                });
            case "ping":
                return Result(id, new JsonObject());
            case "tools/list":
                return Result(id, new JsonObject { ["tools"] = Tools(canManage) });
            case "tools/call":
                return await CallAsync(context, id, parameters, canManage);
            default:
                return Error(id, -32601, "Method not found: " + method);
        }
    }

    private const string Instructions =
        "Administration of an LlmProxy gateway: servers, models, updates, keys, usage and logs of jobs. " +
        "Start with fleet_overview to see what runs where, and list_operations to find anything else. " +
        "admin_read only reads. admin_write changes the production gateway: explain the effect to the owner and set " +
        "confirm=true only after they agreed to that specific change. Prompts, answers and stored secrets are not available.";

    private static JsonArray Tools(bool canManage)
    {
        static JsonObject Tool(string name, string description, JsonObject properties, string[] required, bool readOnly) => new()
        {
            ["name"] = name,
            ["description"] = description,
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object", ["properties"] = properties,
                ["required"] = new JsonArray([.. required.Select(item => (JsonNode)item)]), ["additionalProperties"] = false
            },
            ["annotations"] = new JsonObject { ["readOnlyHint"] = readOnly, ["destructiveHint"] = !readOnly }
        };
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };

        var tools = new JsonArray(
            Tool("whoami", "Which management key this is, what it may do and when it expires.", [], [], true),
            Tool("fleet_overview", "Every server: memory split, running models, what else holds memory and what could be improved.", [], [], true),
            Tool("list_operations", "The administration API operations this key can call, with their parameters and body fields.",
                new JsonObject { ["search"] = Field("string", "Words that must appear in the method or path, for example 'updates' or 'install'.") }, [], true),
            Tool("admin_read", "Call a read (GET) operation of the administration API.",
                new JsonObject
                {
                    ["path"] = Field("string", "Path with the ids filled in, for example /api/admin/models."),
                    ["query"] = Field("object", "Query string parameters.")
                }, ["path"], true));
        if (canManage)
            tools.Add((JsonNode)Tool("admin_write",
                "Call an operation that changes the gateway (POST, PUT, PATCH, DELETE).",
                new JsonObject
                {
                    ["method"] = Field("string", "POST, PUT, PATCH or DELETE."),
                    ["path"] = Field("string", "Path with the ids filled in."),
                    ["body"] = Field("object", "JSON body, when the operation takes one."),
                    ["query"] = Field("object", "Query string parameters."),
                    ["confirm"] = Field("boolean", "True only after the owner agreed to this specific change.")
                }, ["method", "path"], false));
        return tools;
    }

    private static async Task<IResult> CallAsync(HttpContext context, JsonNode id, JsonObject parameters, bool canManage)
    {
        var name = Text(parameters, "name");
        var arguments = parameters["arguments"] as JsonObject ?? [];
        switch (name)
        {
            case "whoami":
                return ToolText(id, JsonSerializer.Serialize(new
                {
                    name = context.User.Identity?.Name,
                    access = ManagementKeyMiddleware.Access(context),
                    expiresAtUtc = context.User.FindFirst(ManagementKeyMiddleware.ExpiryClaim)?.Value
                }));
            case "fleet_overview":
                return await ForwardAsync(context, id, "GET", "/api/admin/fleet/overview", null, null, false);
            case "list_operations":
                var words = (Text(arguments, "search") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var operations = AdminOperationCatalog.Build(context.RequestServices.GetRequiredService<EndpointDataSource>().Endpoints)
                    .Where(item => canManage || item.Access == ManagementAccessPolicy.Read)
                    .Where(item => words.All(word => (item.Method + " " + item.Path).Contains(word, StringComparison.OrdinalIgnoreCase)))
                    .Select(item => string.Join(" | ", new[]
                    {
                        item.Method + " " + item.Path,
                        item.NeedsConfirmation ? "needs confirm" : null,
                        item.Query is null ? null : "query: " + item.Query,
                        item.Body is null ? null : "body: " + item.Body,
                        item.Effect == "Changes the production gateway." ? null : item.Effect
                    }.Where(part => part is not null)));
                return ToolText(id, string.Join('\n', operations));
            case "admin_read":
                return await ForwardAsync(context, id, "GET", Text(arguments, "path"), arguments["query"] as JsonObject, null, false);
            case "admin_write" when canManage:
                var method = Text(arguments, "method")?.ToUpperInvariant();
                if (method is not ("POST" or "PUT" or "PATCH" or "DELETE"))
                    return ToolText(id, "method must be POST, PUT, PATCH or DELETE.", true);
                var confirm = arguments["confirm"] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
                return await ForwardAsync(context, id, method, Text(arguments, "path"), arguments["query"] as JsonObject,
                    arguments["body"], confirm);
            default:
                return Error(id, -32602, "Unknown tool: " + name);
        }
    }

    private static async Task<IResult> ForwardAsync(HttpContext context, JsonNode id, string method, string? path,
        JsonObject? query, JsonNode? body, bool confirm)
    {
        var services = context.RequestServices;
        var root = services.GetRequiredService<McpLoopback>().BaseAddress();
        if (path is null || !path.StartsWith("/api/admin/", StringComparison.Ordinal) || path.AsSpan().IndexOfAny('?', '#') >= 0 ||
            !Uri.TryCreate(root, path, out var target) || !target.AbsolutePath.StartsWith("/api/admin/", StringComparison.Ordinal) ||
            target.Authority != root.Authority)
            return ToolText(id, "path must be an /api/admin/ path without a query string (use the query argument).", true);
        if (query is { Count: > 0 })
            target = new Uri(target + "?" + string.Join('&', query.Select(pair =>
                Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value?.ToString() ?? ""))));

        using var request = new HttpRequestMessage(new HttpMethod(method), target);
        request.Headers.Authorization = AuthenticationHeaderValue.Parse(context.Request.Headers.Authorization.ToString());
        request.Headers.Host = context.Request.Host.Value;
        if (context.Connection.RemoteIpAddress is { } caller)
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", caller.ToString());
        if (confirm) request.Headers.Add(ManagementAccessPolicy.ConfirmHeader, "yes");
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var response = await services.GetRequiredService<IHttpClientFactory>().CreateClient(McpLoopback.ClientName)
            .SendAsync(request, context.RequestAborted);
        var type = response.Content.Headers.ContentType?.MediaType ?? "";
        string text;
        if (type.Length > 0 && !type.Contains("json", StringComparison.OrdinalIgnoreCase) && !type.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            text = $"(binary answer: {type}, {response.Content.Headers.ContentLength?.ToString() ?? "unknown"} bytes)";
        else
        {
            text = await response.Content.ReadAsStringAsync(context.RequestAborted);
            if (text.Length > MaximumResultCharacters)
                text = text[..MaximumResultCharacters] + "\n[truncated: ask for a narrower query]";
        }
        return ToolText(id, $"HTTP {(int)response.StatusCode}\n{text}", !response.IsSuccessStatusCode);
    }

    private static string? Text(JsonObject source, string name) =>
        source[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static IResult ToolText(JsonNode id, string text, bool isError = false) => Result(id, new JsonObject
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError
    });

    private static IResult Result(JsonNode id, JsonObject result) =>
        Results.Json(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result });

    private static IResult Error(JsonNode? id, int code, string message) => Results.Json(new JsonObject
    {
        ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
    });
}
