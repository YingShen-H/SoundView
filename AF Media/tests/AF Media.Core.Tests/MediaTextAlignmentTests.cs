using System.Windows;
using System.Windows.Controls;
using AFMedia.Components.BuiltIn.Media;
using AFMedia.Components.Wpf.BuiltIn.MediaText;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class MediaTextAlignmentTests
{
    [STATestMethod]
    public void CombinedTitleAndArtistAreVerticallyCenteredInsideTheirHost()
    {
        _ = Application.Current ?? new Application();
        var view = new MediaTextView
        {
            DataContext = new MediaTextViewModel(
                "media-text",
                new MediaTextSettings(MediaTextContentKind.TitleAndArtist, false, 14, 2))
        };

        view.Measure(new Size(180, 80));
        view.Arrange(new Rect(0, 0, 180, 80));
        view.UpdateLayout();

        var panel = Assert.IsInstanceOfType<StackPanel>(view.FindName("CombinedTextPanel"));
        Assert.AreEqual(VerticalAlignment.Center, panel.VerticalAlignment);
        Assert.AreEqual(Visibility.Visible, panel.Visibility);
        Assert.IsLessThan(
            view.ActualHeight,
            panel.ActualHeight,
            "组合文字应保留自身高度，再在组件框内整体垂直居中。");
        var topSpace = panel.TransformToAncestor(view).Transform(new Point(0, 0)).Y;
        var bottomSpace = view.ActualHeight - topSpace - panel.ActualHeight;
        Assert.AreEqual(topSpace, bottomSpace, 1,
            "标题和歌手两行应作为整体在组件框内垂直居中。");
    }
}
