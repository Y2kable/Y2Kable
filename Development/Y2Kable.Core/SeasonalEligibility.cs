using System.Text.Json;
namespace Y2Kable.Core;
public sealed record SeasonalWindow(string Id,string Name,int StartMonth,int StartDay,int EndMonth,int EndDay)
{
 public bool Includes(DateTime date) { var n=date.Month*100+date.Day;var a=StartMonth*100+StartDay;var b=EndMonth*100+EndDay;return a<=b?n>=a&&n<=b:n>=a||n<=b; }
 public void Validate(){_=new DateTime(2000,StartMonth,StartDay);_=new DateTime(2000,EndMonth,EndDay);if(string.IsNullOrWhiteSpace(Name)||Name.Length>80||!Guid.TryParse(Id,out _))throw new ArgumentException("Invalid season name or identity.");}
}
public sealed class SeasonalCalendar
{
 public SeasonalWindow[] Windows {get;set;}=[];
 public static bool IsTag(string tag)=>tag.StartsWith("seasonal:",StringComparison.OrdinalIgnoreCase);
 public bool Allows(IEnumerable<string> tags,DateTime date){var ids=tags.Where(IsTag).Select(t=>t[9..]).ToArray();return ids.Length==0||ids.Contains("all")||Windows.Any(w=>ids.Contains(w.Id)&&w.Includes(date));}
 public void Validate(){foreach(var w in Windows)w.Validate();if(Windows.Select(w=>w.Id).Distinct().Count()!=Windows.Length)throw new ArgumentException("Duplicate seasonal identity.");}
 public static SeasonalCalendar Defaults()=>new(){Windows=[new("e3f941e7-0777-4bcf-a083-629bc89c1010","Halloween",10,1,10,31),new("e3f941e7-0777-4bcf-a083-629bc89c1111","Thanksgiving",11,1,11,26),new("e3f941e7-0777-4bcf-a083-629bc89c1212","Christmas / Holidays",11,27,12,25),new("e3f941e7-0777-4bcf-a083-629bc89c0101","New Year’s",12,26,1,1),new("e3f941e7-0777-4bcf-a083-629bc89c0214","Valentine’s",2,1,2,14),new("e3f941e7-0777-4bcf-a083-629bc89c0601","Summer",6,1,8,31)]};
}
public sealed class SeasonalCalendarStore(string? path=null)
{
 public string PathName=>path??Path.Combine(Path.GetDirectoryName(Y2KableRuntimeConfig.ResolveFilePath())!,"seasonal-calendar.json");
 public SeasonalCalendar Load(){var result=File.Exists(PathName)?JsonSerializer.Deserialize<SeasonalCalendar>(File.ReadAllText(PathName))??throw new IOException("Unreadable seasonal dates."):SeasonalCalendar.Defaults();result.Validate();return result;}
 public void Save(SeasonalCalendar value){value.Validate();Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);var temp=PathName+".tmp";File.WriteAllText(temp,JsonSerializer.Serialize(value));if(File.Exists(PathName))File.Replace(temp,PathName,PathName+".bak");else File.Move(temp,PathName);}
}
