namespace GameLens.DeepSeek;

internal static class PromptText
{
    /// <summary>
    /// The game name sits inside a quoted string in the system prompt. It comes from Steam, not from
    /// reviewers, but a newline or a quote could still end that string and add an instruction, so
    /// control characters become spaces, quotes become apostrophes, and the length is capped.
    /// </summary>
    public static string GameName(string name)
    {
        var clean = new string([.. name.Select(c => char.IsControl(c) ? ' ' : c == '"' ? '\'' : c)]).Trim();
        return clean.Length <= 100 ? clean : clean[..100];
    }
}
