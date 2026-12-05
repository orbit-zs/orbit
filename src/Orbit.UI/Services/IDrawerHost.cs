using Orbit.Core.Domain;

namespace Orbit.UI.Services;

/// <summary>Shell coordination only; drawers own their editable state and operations.</summary>
public interface IDrawerHost
{
    OperationMode CurrentMode { get; }
    bool IsBusy { get; }
    bool IsAutoSelecting { get; }
    bool IsUpdatingApp { get; }
    bool ShowSavedBadge { get; }
    string LastError { get; set; }
    string StatusMessage { get; set; }
    void SettingsSaved();
    void ReportCommandError(Exception exception);
    void ActivityChanged();
    void ConfigurationChanged(bool reloadStrategies = false);
    void StrategyChanged();
    void ComponentsRefreshed();
    void ReportLatency(int latency);
    void ServiceModeChanged(ExecutionMode mode);
    void RequestSetup();
    void RequestExit();
    Task RefreshHealthAsync();
    Task SwitchModeAsync(OperationMode mode);
    Task AddHybridDomainsAsync(IReadOnlyList<string> domains, string serviceName);
}
