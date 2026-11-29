using AFMedia.Layout.Defaults;
using AFMedia.Layout.Model;
using AFMedia.Layout.Models;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class LayoutDefaultTemplateTests
{
    [TestMethod]
    public void EmbeddedTemplatesProduceValidSchemaFiveDocument()
    {
        var document = LayoutDefaultTemplates.LoadDocument();

        Assert.AreEqual(LayoutSchemaContract.Version, document.SchemaVersion);
        Assert.IsTrue(LayoutGridConstraintService.IsProfileValid(document.Horizontal));
        Assert.IsTrue(LayoutGridConstraintService.IsProfileValid(document.Vertical));
        Assert.IsNotEmpty(document.Horizontal.Containers);
        Assert.IsNotEmpty(document.Vertical.Containers);
    }
}
