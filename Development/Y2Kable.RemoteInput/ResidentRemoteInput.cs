namespace Y2Kable.RemoteInput;

public static class ResidentRemoteInput
{
    // Only a fresh mapped remote Power press can wake a hidden player.
    public static bool ShouldWake(RoutedKey input) => input.FromRemote && input.Action == RemoteAction.Power
        && !input.Packet.Released && !input.Repeat;
}
