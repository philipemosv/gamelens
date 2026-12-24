namespace GameLens.Infrastructure;

internal static class DataSettings
{
    public const string ClusterIdentifier = "gamelens";
    public const string DatabaseName = "gamelens";
    public const string SecretName = "gamelens/database";

    /// <summary>ACUs. Bounds the worst case (never pausing) at 1 × 730 h × the ACU-hour price.</summary>
    public const double MaxCapacity = 1;

    /// <summary>Alarm when the database has not paused for this long (ServerlessDatabaseCapacity minimum above 0).</summary>
    public const int AwakeAlarmHours = 3;
}
