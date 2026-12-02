using Avalonia;
using Avalonia.Controls;
using VpnZapretTray.Core.Domain;
using VpnZapretTray.UI.Services;

namespace VpnZapretTray.UI.Controls;

public sealed partial class MascotStageControl : UserControl
{
    public static readonly StyledProperty<OperationMode> ModeProperty =
        AvaloniaProperty.Register<MascotStageControl, OperationMode>(nameof(Mode), OperationMode.Off);

    public MascotStageControl()
    {
        InitializeComponent();
        LoadSprites();
        UpdateModeVisuals();
    }

    public OperationMode Mode
    {
        get => GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ModeProperty)
        {
            UpdateModeVisuals();
        }
    }

    private void LoadSprites()
    {
        ImgOff.Source = MascotAssetLoader.LoadSprite(OperationMode.Off);
        ImgZapret.Source = MascotAssetLoader.LoadSprite(OperationMode.Zapret);
        ImgVpn.Source = MascotAssetLoader.LoadSprite(OperationMode.Vpn);
    }

    private void UpdateModeVisuals()
    {
        ImgOff.Opacity = Mode == OperationMode.Off ? 1.0 : 0.0;
        ImgZapret.Opacity = Mode is OperationMode.Zapret or OperationMode.Hybrid ? 1.0 : 0.0;
        ImgVpn.Opacity = Mode == OperationMode.Vpn ? 1.0 : 0.0;

        AuraViolet.IsVisible = Mode == OperationMode.Off;
        AuraCyan.IsVisible = Mode is OperationMode.Zapret or OperationMode.Hybrid;
        ParticlesLayer.IsVisible = Mode is OperationMode.Zapret or OperationMode.Hybrid;
        VpnTunnelLayer.IsVisible = Mode is OperationMode.Vpn or OperationMode.Hybrid;
    }
}
