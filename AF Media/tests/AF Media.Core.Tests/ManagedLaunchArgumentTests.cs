using System.Reflection;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class ManagedLaunchArgumentTests
{
    [TestMethod]
    [DataRow("--soundview-parent-pid=42", 42)]
    [DataRow("--auto-follow-parent-pid=42", 42)]
    [DataRow("--soundview-parent-pid=-1", null)]
    [DataRow("--soundview-parent-pid=0", null)]
    [DataRow("--soundview-parent-pid=invalid", null)]
    public void ParentProcessAcceptsCurrentAndLegacyArguments(string argument, int? expected)
    {
        Assert.AreEqual(expected, Invoke("ParseParentProcessId", [argument]));
    }

    [TestMethod]
    [DataRow("ParseDataDirectory", "data-directory")]
    [DataRow("ParseLogDirectory", "log-directory")]
    public void DirectoryArgumentsPreferSoundViewAndAcceptLegacy(string method, string option)
    {
        Assert.AreEqual("current path", Invoke(method, [$"--soundview-{option}=current path"]));
        Assert.AreEqual("legacy path", Invoke(method, [$"--auto-follow-{option}=legacy path"]));
        Assert.AreEqual("current path", Invoke(method, [$"--auto-follow-{option}=legacy path", $"--soundview-{option}=current path"]));
        Assert.IsNull(Invoke(method, []));
    }

    private static object? Invoke(string methodName, string[] arguments)
    {
        var method = typeof(App).GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic);
        Assert.IsNotNull(method);
        return method.Invoke(null, [arguments]);
    }
}
