using VpnZapretTray.UI.Services;
using Xunit;

namespace VpnZapretTray.Tests;

public sealed class HoverActivationTests
{
    [Fact]
    public void HoverOpensOnceAfterDwellAndCanOpenAgainAfterLeaving()
    {
        HoverActivation hover = new();
        Assert.False(hover.Update(true, false, TimeSpan.Zero));
        Assert.False(hover.Update(true, false, TimeSpan.FromMilliseconds(400)));
        Assert.True(hover.Update(true, false, TimeSpan.FromMilliseconds(480)));
        Assert.False(hover.Update(true, false, TimeSpan.FromSeconds(2)));
        Assert.False(hover.Update(false, false, TimeSpan.FromSeconds(3)));
        Assert.False(hover.Update(true, false, TimeSpan.FromSeconds(4)));
        Assert.True(hover.Update(true, false, TimeSpan.FromMilliseconds(4480)));
    }

    [Fact]
    public void DragAndContextMenuResetTheDwellInsteadOfLeavingHoverStuck()
    {
        HoverActivation hover = new();
        Assert.False(hover.Update(true, false, TimeSpan.Zero));
        Assert.False(hover.Update(true, true, TimeSpan.FromSeconds(1)));
        Assert.False(hover.Update(true, false, TimeSpan.FromSeconds(2)));
        Assert.True(hover.Update(true, false, TimeSpan.FromMilliseconds(2480)));
        hover.Reset();
        Assert.False(hover.Update(true, false, TimeSpan.FromSeconds(3)));
        Assert.True(hover.Update(true, false, TimeSpan.FromMilliseconds(3480)));
    }
}
