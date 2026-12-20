using SplitScreen.Core;
using Xunit;

namespace SplitScreen.Core.Tests;

public class PortableLogicTests
{
    private static LayoutDraft Draft(params NormRect[] zones)
    {
        var d = new LayoutDraft();
        d.Load(zones);
        return d;
    }

    private static readonly NormRect Whole = new(0, 0, 1, 1);

    [Fact]
    public void Draft_coupe_fusionne_et_annule()
    {
        var d = Draft(Whole);
        Assert.True(d.Split(0.5, 0.3, horizontal: false));
        Assert.True(d.Split(0.7, 0.4, horizontal: true));
        Assert.Equal([new(0, 0, 0.5, 1), new(0.5, 0, 0.5, 0.4), new(0.5, 0.4, 0.5, 0.6)], d.Zones);
        Assert.False(d.Split(0.02, 0.5, horizontal: false)); // morceau trop petit
        Assert.Equal(-1, d.MergeCandidate(0, Direction.Right)); // côtés différents
        d.Merge(1, d.MergeCandidate(1, Direction.Down));
        Assert.Equal(2, d.Zones.Count);
        d.Undo();
        Assert.Equal(3, d.Zones.Count);
        d.Reset();
        Assert.Equal([Whole], d.Zones);
        Assert.Empty(new LayoutDefinition("x", "x", d.Zones.ToList()).Validate());
    }

    [Fact]
    public void Draft_deplace_un_separateur_commun_sans_ecraser_de_zone()
    {
        var d = Draft(new(0, 0, 0.5, 0.5), new(0.5, 0, 0.5, 0.5), new(0, 0.5, 0.5, 0.5), new(0.5, 0.5, 0.5, 0.5));
        Assert.Null(d.EdgeAt(0.25, 0.25, 0.01, 0.01));
        var edge = d.EdgeAt(0.505, 0.25, 0.01, 0.01);
        Assert.Equal((true, 0.5), edge);
        d.BeginEdge(edge!.Value);
        d.MoveEdge(0.301, 0.9);
        d.MoveEdge(0.02, 0.9); // les zones de gauche seraient trop petites : ignoré
        d.EndEdge();
        Assert.Equal(0.3, d.Zones[1].X, 6);
        Assert.Equal(0.3, d.Zones[3].X, 6);
        Assert.Empty(new LayoutDefinition("x", "x", d.Zones.ToList()).Validate());
        d.Undo();
        Assert.Equal(0.5, d.Zones[1].X, 6);
    }

    [Fact]
    public void Strut_ne_reduit_que_l_ecran_qui_porte_le_panneau()
    {
        RectI left = new(0, 0, 1920, 1080), right = new(1920, 0, 3200, 1024);
        // Panneau de 30 px en haut de l'écran de droite ; barre de 40 px en bas du bureau (hauteur 1080), sous l'écran de gauche.
        Strut top = new(0, 0, 30, 0, 0, 0, 0, 0, 1920, 3199, 0, 0), bottom = new(0, 0, 0, 40, 0, 0, 0, 0, 0, 0, 0, 1919);
        Assert.Equal(new RectI(0, 0, 1920, 1040), Strut.WorkArea(left, 3200, 1080, [top, bottom]));
        Assert.Equal(new RectI(1920, 30, 3200, 1024), Strut.WorkArea(right, 3200, 1080, [top, bottom]));
        // Dock vertical collé au bord intérieur droit du bureau.
        Assert.Equal(new RectI(1920, 0, 3136, 1024), Strut.WorkArea(right, 3200, 1080, [new(0, 64, 0, 0, 0, 0, 0, 1079, 0, 0, 0, 0)]));
    }

    [Fact]
    public void Edid_donne_fabricant_et_modele()
    {
        byte[] edid = [0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0x10, 0xAC, 0xA8, 0x41, 1, 2, 3, 4];
        Assert.Equal("DEL41A8", Edid.Model(edid));
        Assert.Equal("", Edid.Model([]));
        Assert.Equal("", Edid.Model(new byte[128]));
    }

    [Fact]
    public void Touche_Win_prend_le_nom_du_systeme_sans_changer_la_forme_enregistree()
    {
        var hk = Hotkey.Parse("Ctrl+Alt+Win+Left")!.Value;
        Assert.Equal("Ctrl+Alt+Super+Left", hk.Label(HostOs.Linux));
        Assert.Equal("Ctrl+Alt+Win+Left", hk.Label(HostOs.Windows));
        Assert.Equal("Ctrl+Alt+Win+Left", hk.ToString());
        Assert.Equal(["Alt", "Maj", "Super", "Z"], HotkeyLabels.KeyCaps("Alt+Shift+Win+Z", HostOs.Linux));
    }
}
