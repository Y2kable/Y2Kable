namespace Y2Kable.Core;
public sealed record UpNextOptions(bool TenMinutes=false,bool OneMinute=false,string Background="#A7ADB1",string Text="#F4F09A",bool HalfBackground=false,bool HalfText=false)
{
 public bool? TwoMinutes { get; init; }
 public bool TwoMinuteReminder => TwoMinutes ?? OneMinute;
 public IEnumerable<int> Thresholds => new[]{600,120}.Where(t=>t==600?TenMinutes:TwoMinuteReminder);
 public string Style { get; init; } = "classic";
 public void Validate(){if(Style is not ("classic" or "oversized"))throw new ArgumentException("Choose a valid banner style.");foreach(var s in new[]{Background,Text})if(s.Length!=7||s[0]!='#'||!s[1..].All(Uri.IsHexDigit))throw new ArgumentException("Choose a valid banner color.");}
 public bool Enabled=>TenMinutes||TwoMinuteReminder;
}
