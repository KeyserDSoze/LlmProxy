namespace LlmProxy.Api.Product;

/// <summary>Says why a release could not be looked up, instead of an unexplained 500.</summary>
public sealed class ReleaseListUnavailableMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (ReleaseListUnavailableException exception) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(
                new { error = "release_list_unavailable", message = exception.Message }, context.RequestAborted);
        }
    }
}
