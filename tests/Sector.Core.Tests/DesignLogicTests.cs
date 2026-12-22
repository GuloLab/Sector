using Sector.Core;
using Xunit;

namespace Sector.Core.Tests;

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
        // Palette officielle Sector (Sarcelle / Jade / Graphite / Ardoise)
        Assert.True(ColorContrast.Ratio(0x0F, 0x76, 0x6E, 0xFF, 0xFF, 0xFF) >= 4.5); // #0F766E sur blanc
        Assert.True(ColorContrast.Ratio(0x0F, 0x76, 0x6E, 0xF8, 0xFA, 0xFC) >= 4.5); // #0F766E sur #F8FAFC
        Assert.True(ColorContrast.Ratio(0x2D, 0xD4, 0xBF, 0x17, 0x1B, 0x20) >= 4.5); // #2DD4BF sur #171B20
        Assert.True(ColorContrast.Ratio(0x2D, 0xD4, 0xBF, 0x11, 0x13, 0x15) >= 4.5); // #2DD4BF sur #111315
        Assert.True(ColorContrast.Ratio(0x94, 0xA3, 0xB8, 0x17, 0x1B, 0x20) >= 4.5); // #94A3B8 sur #171B20
        Assert.True(ColorContrast.Ratio(0x47, 0x55, 0x69, 0xF8, 0xFA, 0xFC) >= 4.5); // #475569 sur #F8FAFC
    }
}
