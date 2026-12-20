using Y2Kable.Core;
namespace Y2Kable.Server;

public sealed class StreamsEndpoints(string root, string prefix) : IDisposable
{
    readonly StreamsLibrary library = new(root);
    readonly StreamLinkResolver resolver = new();
    readonly IptvRelay relay = new(prefix: prefix + "/relay");
    public async Task Handle(HttpContext context, string action, Func<string?,bool> authorize)
    {
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            if (action == "manage" && context.Request.Method == "POST")
            {
                if (context.Request.ContentLength > 16384) { context.Response.StatusCode = 413; return; }
                var request = await context.Request.ReadFromJsonAsync<StreamsRequest>(context.RequestAborted);
                if (request is null || !authorize(request.Pin)) { context.Response.StatusCode = 403; await context.Response.WriteAsJsonAsync(new {error="PIN not accepted. Check it and try again shortly."}); return; }
                await context.Response.WriteAsJsonAsync(library.Apply(request), context.RequestAborted);
                return;
            }
            if(context.Request.Method=="DELETE"){
                var close=action.Split('/');
                if(close.Length==4&&close[0]=="relay"){relay.Close(close[1],close[2]);context.Response.StatusCode=204;return;}
            }
            if (context.Request.Method is not ("GET" or "HEAD")) { context.Response.StatusCode = 405; return; }
            if (action.Length == 0)
            {
                var snapshot = library.Load();
                await context.Response.WriteAsJsonAsync(snapshot with { Items = snapshot.Items.Select(i=>i with {Link=""}).ToArray() }, context.RequestAborted);
                return;
            }
            var parts = action.Split('/');
            if (parts.Length == 2 && parts[0] == "play")
            {
                var item = library.Load().Items.SingleOrDefault(i=>i.Id==parts[1]);
                if (item is null) { context.Response.StatusCode=404; return; }
                var resolved = await resolver.Resolve(item.Link, context.RequestAborted);
                await context.Response.WriteAsJsonAsync(new {url=relay.Open(item.Id,resolved.Url,resolved.UserAgent,resolved.Referrer),finiteMedia=resolved.FiniteMedia},context.RequestAborted);
                return;
            }
            if (parts.Length == 4 && parts[0] == "relay")
            { await relay.Send(context,parts[1],parts[2],parts[3]); return; }
            context.Response.StatusCode=404;
        }
        catch (Exception ex) when (!context.Response.HasStarted && ex is ArgumentException or InvalidOperationException or IOException or System.Text.Json.JsonException)
        {
            context.Response.StatusCode = ex is InvalidOperationException ? 409 : ex is ArgumentException ? 400 : 502;
            await context.Response.WriteAsJsonAsync(new {error=ex is ArgumentException or InvalidOperationException ? ex.Message : "The video could not be opened. Check its link, or try another entry."});
        }
    }
    public void Dispose() { resolver.Dispose(); relay.Dispose(); }
}
