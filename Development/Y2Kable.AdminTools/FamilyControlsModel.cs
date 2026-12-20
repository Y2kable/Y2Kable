using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Y2Kable.AdminTools;

public sealed class FamilyClientRow : INotifyPropertyChanged
{
    public string Id { get; }
    public string? ComputerName { get; private set; }
    public bool IsServer { get; }
    public string[] PlaybackChoices => IsServer
        ? ["Use PC setting", "Direct Play", "FFmpeg streaming", "Local media files"]
        : ["Use PC setting", "Direct Play", "FFmpeg streaming"];
    public string PlaybackHelp => IsServer ? "Local media files opens the original files on the server PC, without a video stream." : "Choose how this PC receives video from the server.";
    private FamilyDeviceStatus? _device;
    private bool _statusAvailable=true;
    public bool CanRemove => !IsServer && _device is null;
    public string ProfileStatus => !_statusAvailable ? "Server unavailable · status unknown" : IsServer ? "Server PC · " + (_device?.Online!=true ? "Player closed" : _device.Applied ? "Settings applied" : "Settings pending") : _device is null ? "Not paired · profile only"
        : _device.Online ? "Online · " + (_device.Applied ? "Settings applied" : "Settings pending")
        : "Paired · Offline" + (_device.LastSeen is {} seen ? " · Last seen " + seen.ToLocalTime().ToString("g") : "");
    public string ComputerNameLabel => string.IsNullOrWhiteSpace(ComputerName) ? "Computer name unavailable" : ComputerName;
    private string _name, _start, _end;
    private bool _kidMode, _bedtime;
    private int _playbackMode, _pixelation;
    private int _webPlayback;
    public int WebPlayback { get=>_webPlayback; set=>Set(ref _webPlayback,value); }
    private string? _savedWebOverride;
    internal void MarkSaved() { _savedWebOverride=Policy().WebRoute; }
    public string WebStatus {
        get {
            var route=_device?.WebRoute switch{"host"=>"Via Y2Kable Host","direct"=>"Direct Internet",_=>null};
            bool online=_statusAvailable && _device?.Online==true;
            var status=route is null?"No route reported":(online?"Using: ":"Last reported: ")+route;
            if(_device?.AppliedWebOverride!=_savedWebOverride || (route is null && _savedWebOverride!=null))
                status+=online?" · Pending":" · Pending until reconnect";
            return status;
        }
    }
    public int Pixelation { get => _pixelation; set => Set(ref _pixelation,value); }
    public int PlaybackMode { get => _playbackMode; set => Set(ref _playbackMode,value); }
    public FamilyClientRow(ClientFamilyPolicy policy, HouseholdServerIdentity? server = null)
    {
        IsServer = server?.ProfileId == policy.Id;
        _playbackMode=IsServer && policy.LocalPlayback ? 3 : policy.DirectPlay switch {true=>1,false=>2,_=>0};
        _savedWebOverride=policy.WebRoute;_webPlayback=policy.WebRoute switch{"host"=>1,"direct"=>2,_=>0};
        _pixelation=policy.ChannelSettleMilliseconds switch {1000=>1,500=>2,0=>3,_=>0};
        Id = policy.Id; _name = policy.Name; _start = policy.Start; _end = policy.End; _kidMode = policy.KidMode; _bedtime = policy.Bedtime;
        // Older local profiles did not save a separate hostname. Only identify this
        // machine when its generated local ID matches; never use a custom label.
        ComputerName = policy.Id.Equals("local-" + Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            ? Environment.MachineName : policy.ComputerName;
    }
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Start { get => _start; set => Set(ref _start, value); }
    public string End { get => _end; set => Set(ref _end, value); }
    public bool KidMode { get => _kidMode; set => Set(ref _kidMode, value); }
    public bool Bedtime { get => _bedtime; set => Set(ref _bedtime, value); }
    public ClientFamilyPolicy Policy() => new(Id, Name.Trim(), KidMode, Bedtime,
        FamilySettingsStore.ParseTime(Start).ToString("HH:mm"), FamilySettingsStore.ParseTime(End).ToString("HH:mm"), ComputerName) { WebRoute=WebPlayback switch{1=>"host",2=>"direct",_=>null}, LocalPlayback=IsServer && PlaybackMode==3, DirectPlay=PlaybackMode switch {1=>true,2=>false,_=>(bool?)null}, ChannelSettleMilliseconds=Pixelation switch {1=>1000,2=>500,3=>0,_=>(int?)null} };
    public void UpdateConnection(FamilyDeviceStatus? device,bool available=true)
    {
        _device=device;_statusAvailable=available;
        if(device is not null)ComputerName=device.ComputerName;
        foreach(var name in new[]{nameof(WebStatus),nameof(ProfileStatus),nameof(CanRemove),nameof(ComputerName),nameof(ComputerNameLabel)})
            PropertyChanged?.Invoke(this,new(name));
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    { if (EqualityComparer<T>.Default.Equals(field, value)) return; field = value; PropertyChanged?.Invoke(this, new(name)); }
}

public sealed class FamilyControlsModel : INotifyPropertyChanged
{
    private readonly IFamilyControlsBackend _backend;
    private FamilyDeviceStatus[] _devices=[];
    private FamilySettings _saved = FamilySettings.Empty();
    private HouseholdServerIdentity? _server;
    private string _status = "Rules are enforced by Y2Kable on this PC. Other computers can be paired later.";
    private bool _dirty;
    private int _editEpoch;
    public bool CanSave { get; private set; } = true;
    public ObservableCollection<FamilyClientRow> Clients { get; } = [];
    public bool HasUnsavedChanges { get => _dirty; private set { _dirty = value; Notify(); } }
    public string Status { get => _status; set { _status = value; Notify(); } }
    public bool HasPin => _saved.Pin is not null;
    public string PinButtonText => HasPin ? "CHANGE PIN" : "SET PIN";
    public string TimeZoneLabel => CanSave ? "Bedtime hours use " + TimeZoneInfo.FindSystemTimeZoneById(_saved.TimeZoneId).DisplayName + "." : "Saved timezone could not be loaded.";
    public FamilyControlsModel(FamilySettingsStore store):this(new LocalFamilyControlsBackend(store)) { }
    public FamilyControlsModel(IFamilyControlsBackend backend,bool load=true)
    { _backend = backend; if(load)Reload();else{CanSave=false;Status="Connecting to the household server…";} }
    public void Reload()
    {
        _editEpoch++;
        try
        {
            var snapshot=_backend.Read();_server=snapshot.Server;_saved=snapshot.Settings;_devices=snapshot.Devices;
            _ = TimeZoneInfo.FindSystemTimeZoneById(_saved.TimeZoneId);
            Clients.Clear();
            foreach (var policy in _saved.Clients) AddRow(policy);
            HasUnsavedChanges = false; CanSave = true;
            Status = _backend.IsLive ? "Connected to the household server. PC status updates automatically." : "Local profiles. Pair other PCs through the household web portal.";
        }
        catch (Exception ex) { CanSave = false; Status = "Could not load settings: " + ex.Message; }
        Notify(nameof(CanSave)); Notify(nameof(PinButtonText)); Notify(nameof(TimeZoneLabel));
    }
    private void AddRow(ClientFamilyPolicy policy)
    {
        var row = new FamilyClientRow(policy, _server);
        row.UpdateConnection(_devices.FirstOrDefault(d=>d.ProfileId==policy.Id));
        row.PropertyChanged += (_, e) => {if(e.PropertyName is nameof(FamilyClientRow.Name) or nameof(FamilyClientRow.Start) or nameof(FamilyClientRow.End) or nameof(FamilyClientRow.KidMode) or nameof(FamilyClientRow.Bedtime) or nameof(FamilyClientRow.PlaybackMode) or nameof(FamilyClientRow.WebPlayback) or nameof(FamilyClientRow.Pixelation))HasUnsavedChanges = true;};
        Clients.Add(row);
    }
    public void AddProfile()
    {
        AddRow(new(Guid.NewGuid().ToString("N"), "New PC"));
        HasUnsavedChanges = true;
        Status = "Rename the new profile, then save. Adding a profile does not pair or connect a PC.";
    }
    public void Remove(FamilyClientRow row)
    {
        if (!row.CanRemove) { Status = "Server and paired PC profiles cannot be removed here. Disconnect a client in the web portal first."; return; }
        Clients.Remove(row); HasUnsavedChanges = true;
    }
    public void Save()
    {
        if (!CanSave) throw new InvalidOperationException("Reload valid settings before saving.");
        var snapshot=_backend.Save(_saved with { Clients = Clients.Select(c => c.Policy()).ToList() }, _saved.Revision);
        _editEpoch++;
        _saved=snapshot.Settings;_devices=snapshot.Devices;
        foreach(var row in Clients){row.MarkSaved();row.UpdateConnection(_devices.FirstOrDefault(d=>d.ProfileId==row.Id));}
        HasUnsavedChanges = false;
        Status = "Saved. Connected PCs receive these rules on their next check-in; offline PCs receive them when they reconnect.";
    }
    public async Task SetPinAsync(string current, string next, string confirmation)
    {
        if (!CanSave) throw new InvalidOperationException("Reload valid settings before changing the PIN.");
        if (!HouseholdPin.IsValid(next)) throw new ArgumentException("Use 4–8 digits for the PIN.");
        if (next != confirmation) throw new ArgumentException("The new PINs do not match.");
        var previous = _saved;
        var pin = await Task.Run(() =>
        {
            if (previous.Pin is not null && !previous.Pin.Verify(current)) throw new ArgumentException("The current PIN is incorrect.");
            return HouseholdPin.Create(next);
        });
        // Save only the PIN, leaving any unsaved row edits in the form intact.
        _saved = _backend.Save(previous with { Pin = pin }, previous.Revision).Settings;
        _editEpoch++;
        Notify(nameof(PinButtonText)); Notify(nameof(HasPin));
        Status = "Household PIN saved. Connected PCs receive the updated PIN on their next check-in.";
    }
    private bool _refreshing;
    public async Task RefreshConnectionsAsync()
    {
        if(!_backend.IsLive || _refreshing)return;
        _refreshing=true;
        var epoch=_editEpoch;
        try
        {
            var snapshot=await Task.Run(_backend.Read);
            if(epoch!=_editEpoch)return;
            _devices=snapshot.Devices;
            if(!HasUnsavedChanges && (_saved.Revision!=snapshot.Settings.Revision || !CanSave))
            {
                _saved=snapshot.Settings;_server=snapshot.Server;Clients.Clear();
                foreach(var policy in _saved.Clients)AddRow(policy);
                HasUnsavedChanges=false;Notify(nameof(PinButtonText));Notify(nameof(TimeZoneLabel));
            }
            foreach(var row in Clients)row.UpdateConnection(_devices.FirstOrDefault(d=>d.ProfileId==row.Id));
            if(!CanSave)Status="Connected to the household server.";
            CanSave=true;Notify(nameof(CanSave));Notify(nameof(TimeZoneLabel));
        }
        catch(Exception ex)
        {
            foreach(var row in Clients)row.UpdateConnection(_devices.FirstOrDefault(d=>d.ProfileId==row.Id),false);
            CanSave=false;Notify(nameof(CanSave));Status="Connection unavailable: "+ex.Message;
        }
        finally{_refreshing=false;}
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
