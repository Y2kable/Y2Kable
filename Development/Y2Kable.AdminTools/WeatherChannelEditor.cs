using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;
public sealed class WeatherChannelEditor : StackPanel
{
    readonly TextBox location=new(){Foreground=Brushes.Black};readonly CheckBox music=new(){Content="Background music"},metric=new(){Content="Metric units"},radar=new(){Content="Local radar"},hourly=new(){Content="Hourly forecast"},travel=new(){Content="Travel forecast"};
    public WeatherChannelEditor(WeatherChannel? value){Children.Add(new TextBlock{Text="US city and state, or ZIP code",Margin=new(0,8,0,4)});Children.Add(location);foreach(var box in new[]{music,metric,radar,hourly,travel}){box.Foreground=Brushes.White;box.Margin=new(0,6,0,0);Children.Add(box);}Children.Add(new TextBlock{Text="WeatherStar cycles through the forecast for this location. Internet access and the Microsoft Edge WebView2 Runtime are required.",TextWrapping=TextWrapping.Wrap,Foreground=Brushes.LightSteelBlue,Margin=new(0,8,0,12)});Load(value);}
    public void Load(WeatherChannel? value){location.Text=value?.Location??"";music.IsChecked=value?.Music??true;metric.IsChecked=value?.Metric??false;radar.IsChecked=value?.Radar??true;hourly.IsChecked=value?.Hourly??false;travel.IsChecked=value?.Travel??false;}
    public WeatherChannel Draft(){var result=new WeatherChannel(location.Text.Trim(),music.IsChecked==true,metric.IsChecked==true,radar.IsChecked==true,hourly.IsChecked==true,travel.IsChecked==true);result.Validate();return result;}
}
