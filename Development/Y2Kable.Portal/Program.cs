using Y2Kable.Server;
string? Option(string name) { var i=Array.IndexOf(args,name); return i>=0 && i+1<args.Length ? args[i+1] : null; }
var path=Option("--viewer-config") ?? throw new ArgumentException("Supply the portal configuration.");
var config=NetworkConfig.Load(path);
if(!config.Enabled)throw new InvalidOperationException("The portal is disabled.");
await using var app=PortalHost.Build(config);
await app.RunAsync();
