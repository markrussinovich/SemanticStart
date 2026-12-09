using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml.Linq;

namespace SemanticStart.App;

internal sealed class StartupTask : IDisposable
{
    private const int FileNotFound = unchecked((int)0x80070002);
    private readonly string _userId;
    private readonly dynamic _service;
    private readonly dynamic _folder;

    public StartupTask()
    {
        using var identity = WindowsIdentity.GetCurrent();
        _userId = identity.User!.Value;
        _service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        try
        {
            _service.Connect();
            _folder = _service.GetFolder(@"\");
        }
        catch
        {
            Marshal.ReleaseComObject(_service);
            throw;
        }
    }

    private string TaskName => $"SemanticStart-{_userId}";

    public bool? IsEnabled(string executable)
    {
        dynamic task;
        try
        {
            task = _folder.GetTask(TaskName);
        }
        catch (Exception ex) when (ex.HResult == FileNotFound)
        {
            return null;
        }

        try
        {
            return task.Enabled && MatchesExecutable((string)task.Xml, executable);
        }
        finally
        {
            Marshal.ReleaseComObject(task);
        }
    }

    public void Register(string executable)
    {
        // InteractiveToken keeps the UI in this user's session without storing a password.
        const int createOrUpdate = 6;
        const int interactiveToken = 3;
        dynamic task = _folder.RegisterTask(
            TaskName, BuildXml(executable, _userId), createOrUpdate, _userId, null, interactiveToken, null);
        Marshal.ReleaseComObject(task);
    }

    public void Delete()
    {
        try
        {
            _folder.DeleteTask(TaskName, 0);
        }
        catch (Exception ex) when (ex.HResult == FileNotFound)
        {
        }
    }

    internal static string BuildXml(string executable, string userId)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        return new XElement(ns + "Task",
            new XAttribute("version", "1.2"),
            new XElement(ns + "RegistrationInfo",
                new XElement(ns + "Description", "Starts SemanticStart when you sign in.")),
            new XElement(ns + "Triggers",
                new XElement(ns + "LogonTrigger",
                    new XElement(ns + "Enabled", true),
                    new XElement(ns + "UserId", userId))),
            new XElement(ns + "Principals",
                new XElement(ns + "Principal", new XAttribute("id", "CurrentUser"),
                    new XElement(ns + "UserId", userId),
                    new XElement(ns + "LogonType", "InteractiveToken"),
                    new XElement(ns + "RunLevel", "LeastPrivilege"))),
            new XElement(ns + "Settings",
                new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(ns + "DisallowStartIfOnBatteries", false),
                new XElement(ns + "StopIfGoingOnBatteries", false),
                new XElement(ns + "ExecutionTimeLimit", "PT0S")),
            new XElement(ns + "Actions", new XAttribute("Context", "CurrentUser"),
                new XElement(ns + "Exec",
                    new XElement(ns + "Command", executable),
                    new XElement(ns + "Arguments", "--startup")))).ToString();
    }

    internal static bool MatchesExecutable(string xml, string executable)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var actions = XElement.Parse(xml).Element(ns + "Actions")?.Elements().ToArray();
        return actions is { Length: 1 }
            && actions[0].Name == ns + "Exec"
            && string.Equals((string?)actions[0].Element(ns + "Command"), executable, StringComparison.OrdinalIgnoreCase)
            && (string?)actions[0].Element(ns + "Arguments") == "--startup";
    }

    public void Dispose()
    {
        Marshal.ReleaseComObject(_folder);
        Marshal.ReleaseComObject(_service);
    }
}
