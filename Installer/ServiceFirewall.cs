using System.Runtime.InteropServices;
namespace Y2Kable.Installer;

public static class ServiceFirewall
{
    public static void Update(Installation installation)
    {
        var moves=ServiceNames.FirewallMoves(installation);if(moves.Count==0)return;
        dynamic? policy=null;dynamic? rules=null;
        var touched=new List<(object Rule,string Before)>();
        try {
            policy=Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")??throw new IOException("Windows Firewall is unavailable."));
            rules=policy!.Rules;
            foreach(dynamic rule in rules) {
                bool retained=false;
                try {
                    string before=rule.ApplicationName??"";
                    if(moves.TryGetValue(before,out var next)) {
                        touched.Add(((object)rule,before));retained=true;
                        rule.ApplicationName=next;
                    }
                } finally {if(!retained&&Marshal.IsComObject(rule))Marshal.ReleaseComObject(rule);}
            }
        } catch(Exception ex) when(ex is COMException or UnauthorizedAccessException or IOException) {
            foreach(var change in touched.AsEnumerable().Reverse())try{((dynamic)change.Rule).ApplicationName=change.Before;}catch(COMException){}
            throw new IOException("The service firewall paths could not be updated. Run Host Setup as administrator; existing rules were retained where possible.",ex);
        } finally {
            foreach(var change in touched)if(Marshal.IsComObject(change.Rule))Marshal.ReleaseComObject(change.Rule);
            if(rules is not null&&Marshal.IsComObject(rules))Marshal.ReleaseComObject(rules);
            if(policy is not null&&Marshal.IsComObject(policy))Marshal.ReleaseComObject(policy);
        }
    }
}
