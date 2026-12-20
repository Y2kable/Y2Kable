using System.IO;
using System.Net.Http.Json;
using System.Windows;
using Y2Kable.Core;
namespace Y2Kable;
public partial class MainWindow
{
    WeatherSurface? _weatherView;WeatherChannel? _weather;string? _weatherChannel;long _weatherGeneration;
    void StopWeather(){_weatherGeneration++;_weather=null;_weatherChannel=null;if(_weatherView is {} view){_weatherView=null;VideoInputSurface.Children.Remove(view);view.Dispose();UpdateVideoViewport();}}
    async Task<bool> TryWeather(ChannelInfo channel,long generation,bool banner)
    {
        if(!ChannelDirectory.WeatherChannels.Contains(channel.Id))return false;
        var ticket=++_weatherGeneration;_weatherChannel=channel.Id;
        try
        {
            await _directDeparture;await StopPlaybackAsync();
            var source=await _musicHttp.GetFromJsonAsync<WeatherChannel>(RuntimeConfig.HouseholdServerUrl+"/api/v1/channels/"+channel.Id+"/weather");
            if(ticket!=_weatherGeneration||!_channelCommit.IsCurrent(generation)||_channelDirectoryClosed)return true;
            if(source is null)throw new IOException("Weather settings unavailable.");_weather=source;
            var view=_weatherView=new WeatherSurface();VideoInputSurface.Children.Insert(0,view);System.Windows.Controls.Panel.SetZIndex(view,1);UpdateVideoViewport();
            await view.Open(source,SeriesDataRoot,channel.Id,RuntimeConfig.HouseholdServerUrl,WebContentRoute);
            if(ticket!=_weatherGeneration||!_channelCommit.IsCurrent(generation))return true;
            HideTuningStatic();RememberChannel(channel.Id);SetWeatherMetadata();
            await UpdateWeatherSound();
            if(banner){_channelBannerTimer.Interval=TimeSpan.FromSeconds(3);_channelBannerTimer.Start();}
        }
        catch(Exception ex){PlaybackDiagnostics.Write("weather-open-failed",new{channel=channel.Id,error=ex.Message});if(ticket==_weatherGeneration){StopWeather();ShowTuningFailure();ShowPlaybackNotice("Weather unavailable. Check the internet connection and WebView2 Runtime, then press LIVE.");}}
        return true;
    }
    Task UpdateWeatherSound()=>_weatherView?.SetSound(_displayVolume,_volumeMuted||_fakePowerOff||_bedtimeBlocked||_residentHidden||_weather?.Music!=true)??Task.CompletedTask;
    void SetWeatherMetadata()
    {
        if(_weather is null)return;var now=DateTime.Now;var title=Channels[_channelIndex].Name;var description="Local forecast for "+_weather.Location;
        _currentProgramMetadata=new(title,"","",description,now.Date,now.Date.AddDays(1));ShowNameText.Text=title;ScheduleTimeText.Text="";EpisodeLineText.Text="";EpisodeCodeText.Text="";DescriptionText.Text=description;DescriptionText.Visibility=Visibility.Visible;
    }
}
