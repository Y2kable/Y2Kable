using System.IO;
using System.Net.Http.Json;
using System.Text.Json;
using Y2Kable.Core;
namespace Y2Kable;
public partial class MainWindow
{
    private async Task<object> RequestStreamsManagement(JsonElement data)
    {
        try
        {
            var settings=ClientRuntime.LoadSettings()??throw new IOException();
            var request=data.GetProperty("request").Deserialize<StreamsRequest>()??throw new IOException();
            using var http=ClientRuntime.Configured(settings);http.Timeout=TimeSpan.FromSeconds(15);
            using var response=await http.PostAsJsonAsync("streams/manage",request);
            if(!response.IsSuccessStatusCode)
            {
                var error=await response.Content.ReadFromJsonAsync<JsonElement>();
                return new{ok=false,error=error.TryGetProperty("error",out var value)?value.GetString():"The host could not save this change."};
            }
            return new{ok=true,library=await response.Content.ReadFromJsonAsync<StreamsSnapshot>()};
        }
        catch {return new{ok=false,error="The host could not be reached. Check the connection and try again."};}
    }
}
