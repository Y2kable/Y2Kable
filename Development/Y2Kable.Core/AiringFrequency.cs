namespace Y2Kable.Core;
public sealed record AiringChoice(int? Weight, string Label) { public override string ToString() => Label; }
public static class AiringFrequency
{
    public const int Normal = 50;
    public static readonly AiringChoice[] Choices = [new(100,"100% (Very frequent)"),new(75,"75% (Frequent)"),new(50,"50% (Normal)"),new(25,"25% (Rare)"),new(10,"10% (Seldom)"),new(0,"Never air on live TV")];
    public static bool IsTag(string value) => value.StartsWith("airing:",StringComparison.OrdinalIgnoreCase);
    private static string Scope(int? season) => season.HasValue ? $"airing:season:{season.Value}:" : "airing:";
    // Preserve existing portable tags: former Less often becomes 25%; former Rare becomes 10%.
    private static string Name(int weight) => weight switch {100=>"very-frequent",75=>"frequent",50=>"normal",25=>"less",10=>"rare",0=>"never",_=>throw new ArgumentOutOfRangeException(nameof(weight))};
    public static string Label(int weight) => Choices.Single(c=>c.Weight==weight).Label;
    public static int? Read(IEnumerable<string> tags,int? season=null)
    {
        var set=tags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var weight in new[]{0,10,25,50,75,100}) if(set.Contains(Scope(season)+Name(weight))) return weight;
        return null;
    }
    public static int Resolve(IEnumerable<string> series,IEnumerable<string> file,int? season)
        => Read(file) ?? (season.HasValue ? Read(series,season) : null) ?? Read(series) ?? Normal;
    public static string[] Set(IEnumerable<string> tags,int? weight,int? season=null)
    {
        if(weight.HasValue) _=Name(weight.Value);
        var keys=Choices.Select(w=>Scope(season)+Name(w.Weight!.Value)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return tags.Where(t=>!keys.Contains(t)).Concat(weight.HasValue?[Scope(season)+Name(weight.Value)]:[]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
