using System.Windows.Controls;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Editing;
using AFMedia.LayoutEditor.Wpf.Controls;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class LayoutEditorControlTests
{
    [STATestMethod]
    public void RebindingTheSessionPreservesTheDragVisualAndUsesTheNewDocumentOnNextRender()
    {
        var document = LayoutDefaultTemplates.LoadDocument();
        var oldSession = new LayoutEditorSession(document);
        using var control = new LayoutEditorControl { Session = oldSession };
        var renders = 0;
        var lastProfile = document.Horizontal;
        control.PreviewFactory = profile =>
        {
            renders++;
            lastProfile = profile;
            return new Border();
        };
        var originalVisual = control.PreviewContent;
        var changed = document with { Horizontal = document.Horizontal with { Surface = document.Horizontal.Surface with { GapDip = 7 } } };
        var newSession = new LayoutEditorSession(changed);
        control.RunWithPreviewContentPreserved(() => control.Session = newSession);
        Assert.AreSame(originalVisual, control.PreviewContent, "同步新会话时不能销毁仍在拖动的预览。");
        Assert.AreEqual(1, renders);
        oldSession.Select("always-trailing");
        Assert.AreEqual(1, renders, "旧会话不应继续驱动预览。");
        newSession.Select("always-trailing");
        Assert.AreEqual(2, renders);
        Assert.AreSame(changed.Horizontal, lastProfile);
    }

    [STATestMethod]
    public void SuspendedPreviewRenderKeepsExistingVisualUntilResumed()
    {
        var session = new LayoutEditorSession(LayoutDefaultTemplates.LoadDocument());
        var control = new LayoutEditorControl
        {
            Session = session
        };
        var renders = 0;
        control.PreviewFactory = _ =>
        {
            renders++;
            return new Border();
        };

        var initialContent = control.PreviewContent;
        control.RunWithPreviewContentPreserved(() => session.Select("media-interaction"));

        Assert.AreEqual(1, renders);
        Assert.AreSame(initialContent, control.PreviewContent);

        session.Select(null);

        Assert.AreEqual(2, renders);
    }
}
