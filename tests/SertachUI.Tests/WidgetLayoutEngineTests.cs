using System.Windows;
using SertachUI.Widgets;
using Xunit;

namespace SertachUI.Tests;

public sealed class WidgetLayoutEngineTests
{
    [Theory]
    [InlineData(1920, 1080, false)]
    [InlineData(1920, 1080, true)]
    [InlineData(2560, 1440, false)]
    [InlineData(1366, 768, true)]
    public void ComputeDesktopGridMetrics_PreservesSymmetricMargins(double w, double h, bool inverted)
    {
        var m = WidgetLayoutEngine.ComputeDesktopGridMetrics(w, h, inverted);

        Assert.True(m.MaxCols >= 1);
        Assert.True(m.MaxRows >= 1);
        Assert.True(m.EdgeMarginX >= WidgetLayoutEngine.DesktopMarginX);
        Assert.True(m.EdgeMarginY >= WidgetLayoutEngine.DesktopMarginY);
        Assert.Equal(m.EdgeMarginY, m.MarginBottom);
        Assert.Equal(inverted ? WidgetLayoutEngine.DesktopDockZoneH + m.EdgeMarginY : m.EdgeMarginY, m.MarginTop);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ComputeWidgetLayout_DefaultWidgetsHaveZeroOverlapAndStayInBounds(bool inverted)
    {
        const double w = 1920;
        const double h = 1080;
        var rects = WidgetLayoutEngine.ComputeWidgetLayout(
            WidgetLayoutEngine.DefaultActiveWidgets,
            savedPositions: null,
            boundsW: w,
            boundsH: h,
            inverted: inverted);

        Assert.Equal(WidgetLayoutEngine.DefaultActiveWidgets.Length, rects.Count);

        for (int i = 0; i < rects.Count; i++)
        {
            var a = new Rect(rects[i].X, rects[i].Y, rects[i].Width, rects[i].Height);
            Assert.True(a.Left >= 0 && a.Right <= w, $"Widget {rects[i].Id} out of horizontal bounds.");
            Assert.True(a.Top >= 0 && a.Bottom <= h, $"Widget {rects[i].Id} out of vertical bounds.");

            for (int j = i + 1; j < rects.Count; j++)
            {
                var b = new Rect(rects[j].X, rects[j].Y, rects[j].Width, rects[j].Height);
                Assert.False(a.IntersectsWith(b), $"Widgets {rects[i].Id} and {rects[j].Id} overlap.");
            }
        }
    }

    [Fact]
    public void FindOpenWidgetPosition_AvoidsExistingWidgets()
    {
        var meta = WidgetLayoutEngine.Map["calendar"];
        var occupied = new List<WidgetLayoutRect>
        {
            new("blocker", 0, 0, 600, 400),
        };

        var found = WidgetLayoutEngine.FindOpenWidgetPosition("calendar", occupied, 1920, 1080, inverted: false);
        Assert.NotNull(found);
        var placed = new Rect(found!.Value.X, found.Value.Y, meta.Width, meta.Height);
        var blocker = new Rect(0, 0, 600, 400);
        Assert.False(placed.IntersectsWith(blocker));
    }
}
