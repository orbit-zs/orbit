using Avalonia.Media;
using Orbit.Core.Domain;

namespace Orbit.UI.ViewModels;

public sealed record StrategyOption(string FileName, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record VpnClientOption(VpnClientKind Kind, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record DiagnosticEndpointTile(string Host, string LatencyText, bool IsReachable, string DetailText);

public sealed record ServiceProbeTileView(
    string ServiceId,
    string DisplayName,
    string Summary,
    bool IsOk,
    bool CanAddToHybrid,
    IBrush StatusBrush,
    IReadOnlyList<string> Domains);

public sealed record LogEntryView(string Timestamp, string Level, string Category, string Message, IBrush LevelBrush);

