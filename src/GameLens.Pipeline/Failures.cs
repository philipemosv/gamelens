namespace GameLens.Pipeline;

/// <summary>
/// A request that cannot succeed by trying again (a game with no reviews, a cost cap, a missing
/// snapshot). The message is acknowledged and the reason written to the status file: retrying
/// would only repeat the failure, and for the analysis it could pay again.
/// </summary>
public sealed class TerminalPipelineException(string message) : Exception(message);
