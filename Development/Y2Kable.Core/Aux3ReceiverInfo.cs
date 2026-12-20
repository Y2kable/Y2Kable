namespace Y2Kable;
// Presence only. Media travels directly between the selected Sender and viewer.
public sealed record Aux3ReceiverInfo(string Id,string Name,string ComputerName,string Address,int Port,string Fingerprint,string Status,int Version=2) {
 public string HouseholdId {get;init;}="";
 public bool Valid => Guid.TryParse(Id,out _) && Name is {Length:>0 and <=100} && ComputerName is {Length:>0 and <=100} && Port is >0 and <=65535 && Fingerprint is {Length:64} && Fingerprint.All(Uri.IsHexDigit) && Status is "Available" or "Busy" or "Hidden in Kid Mode";
}
