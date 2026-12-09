using System.Xml.Linq;
using SemanticStart.App;

namespace SemanticStart.Tests;

public sealed class StartupTaskTests
{
    private const string Executable = @"C:\Apps & Tools\SemanticStart.App.exe";
    private const string UserId = "S-1-5-21-123-456-789-1001";
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    [Fact]
    public void TaskRunsAtLogonInTheCurrentUsersUnelevatedInteractiveSession()
    {
        var task = XElement.Parse(StartupTask.BuildXml(Executable, UserId));
        var trigger = Assert.Single(task.Element(Ns + "Triggers")!.Elements());
        Assert.Equal(Ns + "LogonTrigger", trigger.Name);
        Assert.Equal(UserId, (string?)trigger.Element(Ns + "UserId"));
        Assert.Null(trigger.Element(Ns + "Delay"));

        var principal = task.Element(Ns + "Principals")!.Element(Ns + "Principal")!;
        Assert.Equal(UserId, (string?)principal.Element(Ns + "UserId"));
        Assert.Equal("InteractiveToken", (string?)principal.Element(Ns + "LogonType"));
        Assert.Equal("LeastPrivilege", (string?)principal.Element(Ns + "RunLevel"));
    }

    [Fact]
    public void LongRunningTrayAppIsNotBlockedOrStoppedByBatteryOrTimeLimits()
    {
        var settings = XElement.Parse(StartupTask.BuildXml(Executable, UserId)).Element(Ns + "Settings")!;
        Assert.Equal("false", (string?)settings.Element(Ns + "DisallowStartIfOnBatteries"));
        Assert.Equal("false", (string?)settings.Element(Ns + "StopIfGoingOnBatteries"));
        Assert.Equal("PT0S", (string?)settings.Element(Ns + "ExecutionTimeLimit"));
        Assert.Equal("IgnoreNew", (string?)settings.Element(Ns + "MultipleInstancesPolicy"));
    }

    [Fact]
    public void ExecutablePathIsXmlEscapedAndPassedSeparatelyFromArguments()
    {
        var xml = StartupTask.BuildXml(Executable, UserId);
        var action = XElement.Parse(xml).Element(Ns + "Actions")!.Element(Ns + "Exec")!;
        Assert.Equal(Executable, (string?)action.Element(Ns + "Command"));
        Assert.Equal("--startup", (string?)action.Element(Ns + "Arguments"));
        Assert.True(StartupTask.MatchesExecutable(xml, Executable.ToUpperInvariant()));
        Assert.False(StartupTask.MatchesExecutable(xml, @"C:\Other\SemanticStart.App.exe"));
    }

    [Fact]
    public void UnrelatedArgumentsOrAdditionalActionsAreNotOurStartupRegistration()
    {
        var task = XElement.Parse(StartupTask.BuildXml(Executable, UserId));
        var actions = task.Element(Ns + "Actions")!;
        actions.Element(Ns + "Exec")!.Element(Ns + "Arguments")!.Value = "--mcp";
        Assert.False(StartupTask.MatchesExecutable(task.ToString(), Executable));

        actions.Element(Ns + "Exec")!.Element(Ns + "Arguments")!.Value = "--startup";
        actions.Add(new XElement(actions.Element(Ns + "Exec")!));
        Assert.False(StartupTask.MatchesExecutable(task.ToString(), Executable));
    }
}
