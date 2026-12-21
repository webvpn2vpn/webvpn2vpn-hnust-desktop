using WebVpnHome.Core;

namespace WebVpnHome.CoreRunner;

/// <summary>Thrown when the sing-box child process cannot be started or commanded. Messages are readable Chinese.</summary>
public sealed class CoreRunnerException : WebVpnException
{
    public CoreRunnerException(string message) : base(message)
    {
    }
}

/// <summary>Lifecycle state of the managed sing-box child process.</summary>
public enum CoreRunState
{
    Idle,
    Starting,
    Running,
    Failed
}

public sealed class CoreStateChangedEventArgs : EventArgs
{
    public CoreStateChangedEventArgs(CoreRunState state, CoreRunState previousState, string? error)
    {
        State = state;
        PreviousState = previousState;
        Error = error;
    }

    public CoreRunState State { get; }

    public CoreRunState PreviousState { get; }

    public string? Error { get; }
}
