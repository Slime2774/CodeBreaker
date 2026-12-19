namespace CodeBreaker.Client.Editor;

public enum ConnectionStateKind
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting
}

public sealed record SignalRHeaderStatus(
    ConnectionStateKind State,
    string Label,
    string HexColor,
    bool IsBusy);