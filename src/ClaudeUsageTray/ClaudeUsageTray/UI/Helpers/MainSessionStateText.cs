using ClaudeUsageTray.Tasks.Enums;

namespace ClaudeUsageTray.UI.Helpers;

/// <summary>Resource key of the main-session line for each <see cref="MainSessionState"/> (a test checks every value has one in every language).</summary>
public static class MainSessionStateText
{
    public static string ResourceKey(MainSessionState state) => state switch
    {
        MainSessionState.Unknown => "TaskMonitorMainUnknown",
        MainSessionState.Running => "TaskMonitorMainRunning",
        MainSessionState.Waiting => "TaskMonitorMainWaiting",
        MainSessionState.AwaitingUser => "TaskMonitorMainAwaitingUser",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "MainSessionState without a label."),
    };
}
