namespace ClaudeUsageTray.Tray.Enums;

/// <summary>The usage icons. Not the <c>NOTIFYICONDATA.uID</c>: that is the position slot (see UsageTrayController).</summary>
public enum UsageIconKind : uint
{
    Session = 1,
    Weekly = 2,

    /// <summary>Opt-in Fable weekly limit (<c>weekly_fable</c>); always placed after the other two.</summary>
    Fable = 3,
}
