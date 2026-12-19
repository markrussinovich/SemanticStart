using SemanticStart.App;
using Xunit;

namespace SemanticStart.Tests;

/// <summary>
/// Covers the two decisions behind the pinned taskbar button: whether a launch opens the search
/// box, and whether a button already on the taskbar is this copy's.
/// </summary>
public sealed class TaskbarButtonTests
{
    private const string Exe = @"C:\Apps\SemanticStart\SemanticStart.App.exe";

    /// <summary>
    /// The pinned button starts the exe with no arguments, so a plain launch has to open the search
    /// box; sign-in, MCP and self-test launches have nobody waiting for it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(true, "--some-future-flag")]
    [InlineData(false, "--startup")]
    [InlineData(false, "--MCP")]
    [InlineData(false, "--selftest")]
    public void OnlyALaunchByAPersonOpensTheSearchBox(bool expected, params string[] args)
    {
        Assert.Equal(expected, App.App.IsInteractiveLaunch(args));
    }

    /// <summary>
    /// A second SemanticStart button would leave the user guessing which one works, so a pin from
    /// another copy - unpacked in another folder, or pinned by hand before the app had an id - is
    /// reported instead of pinned beside, while the user's other apps are ignored, including one
    /// that merely shares the file name but carries an id of its own.
    /// </summary>
    [Theory]
    [InlineData(nameof(TaskbarPin.PinOwner.ThisCopy), TaskbarPin.AppUserModelId, TaskbarPin.AppUserModelId, Exe)]
    [InlineData(nameof(TaskbarPin.PinOwner.ThisCopy), null, TaskbarPin.AppUserModelId, @"c:\apps\semanticstart\semanticstart.app.exe")]
    [InlineData(nameof(TaskbarPin.PinOwner.ThisCopy), TaskbarPin.AppUserModelId, null, Exe)]
    [InlineData(nameof(TaskbarPin.PinOwner.OtherCopy), TaskbarPin.AppUserModelId, TaskbarPin.AppUserModelId, @"D:\Downloads\SemanticStart\SemanticStart.App.exe")]
    [InlineData(nameof(TaskbarPin.PinOwner.OtherCopy), @"D:\Old\SemanticStart.App.exe", null, @"D:\Old\SemanticStart.App.exe")]
    [InlineData(nameof(TaskbarPin.PinOwner.None), null, null, @"C:\Windows\System32\notepad.exe")]
    [InlineData(nameof(TaskbarPin.PinOwner.None), null, "Contoso.Notes", @"D:\Contoso\SemanticStart.App.exe")]
    [InlineData(nameof(TaskbarPin.PinOwner.None), "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", null, null)]
    public void APinnedButtonIsThisCopysOnlyWhenItCarriesTheIdAndStartsThisExe(string expected, string? pinnedId, string? linkId, string? linkTarget)
    {
        Assert.Equal(expected, TaskbarPin.Owner(pinnedId, linkId, linkTarget, Exe).ToString());
    }

    [Theory]
    [InlineData(true, TaskbarPin.AppUserModelId, null, Exe)]
    [InlineData(true, null, TaskbarPin.AppUserModelId, Exe)]
    [InlineData(false, TaskbarPin.AppUserModelId, null, null)]
    [InlineData(false, TaskbarPin.AppUserModelId, null, @"D:\Downloads\SemanticStart\SemanticStart.App.exe")]
    [InlineData(false, TaskbarPin.AppUserModelId, "Contoso.Notes", Exe)]
    public void UnpinningRequiresAConfirmedShortcutForThisExecutable(bool expected, string? pinnedId, string? linkId, string? target)
    {
        Assert.Equal(expected, TaskbarPin.CanRemove(pinnedId, linkId, target, Exe));
    }
}
