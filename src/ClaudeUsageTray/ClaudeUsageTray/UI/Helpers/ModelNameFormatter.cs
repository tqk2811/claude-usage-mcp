namespace ClaudeUsageTray.UI.Helpers;

/// <summary>Short model names for the task monitor.</summary>
public static class ModelNameFormatter
{
    private const string Prefix = "claude-";

    /// <summary>The model without its leading <c>claude-</c> (case ignored), e.g. <c>opus-5-5</c>; empty for none.</summary>
    public static string Short(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return "";
        string trimmed = model.Trim();
        return trimmed.Length > Prefix.Length && trimmed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed[Prefix.Length..]
            : trimmed;
    }
}
