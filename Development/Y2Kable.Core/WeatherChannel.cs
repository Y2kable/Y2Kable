namespace Y2Kable.Core;
public sealed record WeatherChannel(string Location,bool Music=true,bool Metric=false,bool Radar=true,bool Hourly=false,bool Travel=false)
{
    public void Validate(){if(string.IsNullOrWhiteSpace(Location)||Location.Length>160||Location.Any(char.IsControl))throw new ArgumentException("Enter a US city and state or ZIP code.");}
    public string Query=>"?latLonQuery="+Uri.EscapeDataString(Location)+"&kiosk=true&wide=false&enhanced=false&mediaPlaying="+Music.ToString().ToLowerInvariant()+"&units="+(Metric?"si":"us")+"&radar="+Radar.ToString().ToLowerInvariant()+"&hourly="+Hourly.ToString().ToLowerInvariant()+"&travel="+Travel.ToString().ToLowerInvariant();
    public static string Assets(){for(var d=new DirectoryInfo(AppContext.BaseDirectory);d is not null;d=d.Parent){foreach(var p in new[]{Path.Combine(d.FullName,"Weather"),Path.Combine(d.FullName,"Source","Weather")})if(File.Exists(Path.Combine(p,"index.html")))return p;}throw new IOException("WeatherStar components are missing. Restore the complete O2 package.");}
}
