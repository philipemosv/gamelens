using System.Globalization;

namespace GameLens.Core.Steam;

/// <summary>
/// Identifier of a Steam application (for example, 814380 for Sekiro).
/// Wrapping the raw number prevents mixing it up with other integers,
/// such as review ids or page counts.
/// </summary>
public readonly record struct SteamAppId
{
    public uint Value { get; }

    public SteamAppId(uint value)
    {
        ArgumentOutOfRangeException.ThrowIfZero(value);
        Value = value;
    }

    public static bool TryParse(string? text, out SteamAppId appId)
    {
        if (uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0)
        {
            appId = new SteamAppId(value);
            return true;
        }

        appId = default;
        return false;
    }

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}
