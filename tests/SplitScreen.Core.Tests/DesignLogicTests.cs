using SplitScreen.Core;
using Xunit;

namespace SplitScreen.Core.Tests;

public class DesignLogicTests
{
    [Fact]
    public void KeyCaps_AbregeLePrefixeModEtTraduitLesTouches()
    {
        Assert.Equal(["Mod", "←"], HotkeyLabels.KeyCaps("Ctrl+Alt+Win+Left"));
        Assert.Equal(["Mod", "Entrée"], HotkeyLabels.KeyCaps("Ctrl+Alt+Win+Enter"));
        Assert.Equal(["Alt", "Maj", "Win", "Pg↓"], HotkeyLabels.KeyCaps("Alt+Shift+Win+PageDown", HostOs.Windows));
        Assert.Equal(["Alt", "Maj", "Super", "Pg↓"], HotkeyLabels.KeyCaps("Alt+Shift+Win+PageDown", HostOs.Linux));
        Assert.Empty(HotkeyLabels.KeyCaps(""));
        Assert.Empty(HotkeyLabels.KeyCaps(null));
    }

    [Fact]
    public void ChaqueActionAppartientAUnGroupeConnu()
    {
        foreach (var a in Enum.GetValues<HotkeyAction>())
            Assert.Contains(HotkeyLabels.GroupOf(a), HotkeyLabels.Groups);
        Assert.Equal("Fenêtre active", HotkeyLabels.GroupOf(HotkeyAction.MaximizeInZone));
        Assert.Equal("Déplacer la fenêtre", HotkeyLabels.GroupOf(HotkeyAction.SendToZone5));
        Assert.Equal("Zones et dispositions", HotkeyLabels.GroupOf(HotkeyAction.PreviousLayout));
    }

    private static readonly SettingsSearch.Entry[] Entries =
    [
        new("Marge entre zones", "screens"),
        new("Démarrer avec Windows", "options"),
        new("Applications ignorées", "rules"),
        new("Bouton Agrandir des fenêtres", "options"),
    ];

    [Fact]
    public void Recherche_IgnoreCasseEtAccents_EtClasseLeDebutDAbord()
    {
        Assert.Equal("options", SettingsSearch.Find("demarrer", Entries).First().Page);
        Assert.Equal("rules", SettingsSearch.Find("IGNORÉ", Entries).Single().Page);
        var r = SettingsSearch.Find("ag", Entries);   // « Agrandir » (début de mot) avant aucun autre
        Assert.Equal("Bouton Agrandir des fenêtres", r.First().Text);
        Assert.Empty(SettingsSearch.Find("   ", Entries));
        Assert.Empty(SettingsSearch.Find("introuvable", Entries));
    }

    [Fact]
    public void Contraste_ValeursWcagConnues()
    {
        Assert.Equal(21, ColorContrast.Ratio(0, 0, 0, 255, 255, 255), 1);
        Assert.Equal(1, ColorContrast.Ratio(90, 90, 90, 90, 90, 90), 3);
        Assert.True(ColorContrast.Ratio(0x00, 0x5F, 0xB8, 255, 255, 255) >= 4.5); // accent de repli, thème clair
        Assert.True(ColorContrast.Ratio(0x5F, 0x5F, 0x5F, 0xF3, 0xF3, 0xF3) >= 4.5); // texte secondaire sur le fond
    }
}
