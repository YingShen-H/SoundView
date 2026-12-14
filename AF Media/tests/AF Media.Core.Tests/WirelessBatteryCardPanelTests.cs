using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AFMedia.Controls;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class WirelessBatteryCardPanelTests
{
    [STATestMethod]
    [DataRow(1, 0, 1)]
    [DataRow(2, 1, 1)]
    [DataRow(3, 1, 2)]
    [DataRow(4, 2, 2)]
    [DataRow(5, 2, 3)]
    [DataRow(6, 3, 3)]
    [DataRow(9, 4, 5)]
    public void CardsStayInTwoCenteredRowsWithoutOverlap(int count, int top, int bottom)
    {
        var panel = new WirelessBatteryCardPanel();
        for (var i = 0; i < count; i++)
        {
            panel.Children.Add(new Border { MinHeight = i == 0 ? 195 : 120 });
        }
        panel.Measure(new Size(930, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 930, panel.DesiredSize.Height));
        var boxes = panel.Children.Cast<UIElement>().Select(child =>
            new Rect(VisualTreeHelper.GetOffset(child).X, VisualTreeHelper.GetOffset(child).Y,
                child.RenderSize.Width, child.RenderSize.Height)).ToArray();
        var rows = boxes.GroupBy(box => box.Top).Select(row => row.ToArray()).ToArray();
        CollectionAssert.AreEqual(top == 0 ? new[] { bottom } : new[] { top, bottom },
            rows.Select(row => row.Length).ToArray());
        foreach (var row in rows)
        {
            Assert.AreEqual(930, row[0].Left + row[^1].Right, 0.01);
            for (var i = 1; i < row.Length; i++) Assert.IsLessThan(row[i].Left, row[i - 1].Right);
        }
        if (top > 0) Assert.IsGreaterThanOrEqualTo(boxes.Take(top).Max(b => b.Bottom), boxes[top].Top);
        Assert.AreEqual(boxes.Max(box => box.Bottom), panel.DesiredSize.Height, 0.01);
    }
}
