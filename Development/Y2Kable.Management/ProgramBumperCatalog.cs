using Y2Kable.Core;
namespace Y2Kable.AdminTools;
public static class ProgramBumperCatalog
{
    public static NetworkBumper[] ForChannel(string channel) => Assignments().Where(a=>a.ChannelId==channel)
        .SelectMany(a=>a.PreShowBumpers).Select(b=>b.Video).DistinctBy(b=>b.TunarrId).ToArray();
    public static NetworkBumper[] All() => Assignments().SelectMany(a=>a.PreShowBumpers).Select(b=>b.Video).DistinctBy(b=>b.TunarrId).ToArray();
    static IEnumerable<ChannelAssignment> Assignments()=>ProgramInventory.Load(includeArchive:true).Where(p=>p.Enabled).SelectMany(p=>p.Edit.EffectiveChannels);
}
