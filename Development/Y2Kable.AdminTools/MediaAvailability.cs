using System.IO;
using System.Text.Json;
namespace Y2Kable.Library;
public sealed class MediaAvailability
{
    private readonly string _root;
    private readonly HashSet<string> _blocked;
    public MediaAvailability(string? root = null, string? catalog = null, string? stateRoot = null,bool includeOutOfRotation=false)
    {
        var runtime=Y2Kable.Core.Y2KableRuntimeConfig.Load();
        root ??= runtime.MediaRoot; catalog ??= runtime.ProgramCatalogRoot;
        _root=root;
        using var library=new LibraryMaintenance(media:root,catalog:catalog,stateRoot:stateRoot);
        _blocked=library.Excluded(includeOutOfRotation); _blocked.UnionWith(library.Load().Forgotten);
    }
    public bool PathAvailable(string path)
    { try { return !string.IsNullOrWhiteSpace(path) && !_blocked.Contains(path) && LibraryMaintenance.ExistsChecked(path); } catch(IOException){return false;} catch(UnauthorizedAccessException){return false;} catch(ArgumentException){return false;} }
    public bool ProgramAvailable(JsonElement program)
    {
        if(program.TryGetProperty("externalId",out var id) && id.ValueKind==JsonValueKind.String && id.GetString() is { } path && Path.IsPathRooted(path)) return PathAvailable(path);
        return !program.TryGetProperty("state",out var state) || state.GetString()!="missing";
    }
}
