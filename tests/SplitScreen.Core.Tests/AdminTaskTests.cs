using System.Xml.Linq;
using SplitScreen.Core;

namespace SplitScreen.Core.Tests;

public class AdminTaskTests
{
    [Theory]
    [InlineData(@"C:\Program Files\SplitScreen\SplitScreen.exe", true)]
    [InlineData(@"c:\program files (x86)\SplitScreen.exe", true)]
    [InlineData(@"C:\Program Files Perso\SplitScreen.exe", false)]
    [InlineData(@"C:\Users\A\Downloads\SplitScreen.exe", false)]
    [InlineData(@"D:\Program Files\SplitScreen.exe", false)]
    public void Only_program_files_is_protected(string exe, bool expected) =>
        Assert.Equal(expected, AdminTask.IsProtected(exe, @"C:\Program Files", @"C:\Program Files (x86)\", ""));

    [Theory]
    [InlineData(false, false, false, false, true, true)]  // double-clic sur l'exe
    [InlineData(false, true, false, false, true, false)]  // ouverture de session, réduit
    [InlineData(false, true, false, false, false, true)]  // ouverture de session, réglage désactivé
    [InlineData(false, false, true, false, true, false)]  // configuration de test
    [InlineData(true, false, true, false, true, true)]    // --ui
    [InlineData(false, false, false, true, true, false)]  // --editor
    public void Window_opens_unless_started_at_logon(bool asked, bool atLogon, bool customConfig, bool editor, bool minimized, bool opens) =>
        Assert.Equal(opens, Startup.OpensWindow(asked, atLogon, customConfig, editor, minimized));

    [Fact]
    public void Task_definition_is_escaped_and_never_stops_the_application()
    {
        const string exe = @"C:\Program Files\A & B\SplitScreen.exe";
        var x = XDocument.Parse(AdminTask.Xml(exe, @"PC\Zoé"));
        string Value(string name) => x.Descendants().First(e => e.Name.LocalName == name).Value;
        Assert.Equal(exe, Value("Command"));
        Assert.Equal("--startup", Value("Arguments"));
        Assert.Equal(@"PC\Zoé", Value("UserId"));
        Assert.Equal("HighestAvailable", Value("RunLevel"));
        Assert.Equal("false", Value("DisallowStartIfOnBatteries"));
        Assert.Equal("false", Value("StopIfGoingOnBatteries"));
        Assert.Equal("PT0S", Value("ExecutionTimeLimit"));
    }
}
