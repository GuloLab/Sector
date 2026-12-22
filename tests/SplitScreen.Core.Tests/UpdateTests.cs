using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using SplitScreen.Core;
using Xunit;

namespace SplitScreen.Core.Tests;

/// <summary>Recherche, téléchargement et échange de l'exécutable, sans réseau : réponses factices de GitHub.</summary>
public sealed class UpdateTests : IDisposable
{
    private const string Abc = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"; // empreinte de « abc »
    private static readonly DateOnly Monday = new(2026, 12, 21);
    private readonly string _root = Directory.CreateTempSubdirectory("splitscreen").FullName;
    private string Exe => Path.Combine(_root, "app", "SplitScreen.exe");

    public UpdateTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Exe)!);
        File.WriteAllText(Exe, "ancienne");
    }

    public void Dispose() => Directory.Delete(_root, true);

    private sealed class GitHub(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request.RequestUri!));
        }
    }

    private static HttpResponseMessage Text(string body, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(body) };

    private static string Release(string tag = "v1.6.0", bool draft = false, bool preview = false, string name = "SplitScreen-1.6.0-win-x64-portable.zip",
        string size = "3", string digest = "sha256:" + Abc) =>
        $$"""{"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(preview ? "true" : "false")}},"assets":[{"name":"autre.txt","size":1,"digest":null},{"name":"{{name}}","size":{{size}},"digest":"{{digest}}","browser_download_url":"https://exemple.invalid/x.zip"}]}""";

    [Theory]
    [InlineData("v1.6.0", "1.6.0")]
    [InlineData("v1.5.10", "1.5.10")] // 10 vient après 9
    [InlineData("v1.5.9", null)]
    [InlineData("v1.4.9", null)]
    [InlineData("1.6.0", null)]
    [InlineData("v1.6", null)]
    [InlineData("v1.6.0-beta.1", null)]
    [InlineData("v1.6.0/../../autre", null)]
    [InlineData("v99999.0.0", null)]
    public void SeulUnNumeroPlusRecentEtBienForme_EstPropose(string tag, string? offered) => Assert.Equal(offered, Updates.Newer(Release(tag), "1.5.9"));

    [Fact]
    public void BrouillonsEtPreversions_SontIgnores()
    {
        Assert.Null(Updates.Newer(Release(draft: true), "1.5.9"));
        Assert.Null(Updates.Newer(Release(preview: true), "1.5.9"));
        Assert.Null(Updates.PackageOf(Release(preview: true), "1.6.0"));
    }

    [Fact]
    public void Adresse_JamaisRepriseDeLaReponse()
    {
        Assert.Equal(new Package("https://github.com/GuloLab/SplitScreen/releases/download/v1.6.0/SplitScreen-1.6.0-win-x64-portable.zip", 3, Abc), Updates.PackageOf(Release(), "1.6.0"));
        foreach (var json in new[] { Release("v1.7.0"), Release(name: "autre.zip"), Release(size: "0"), Release(size: "99999999999"), Release(digest: ""), Release(digest: "md5:00") })
            Assert.Null(Updates.PackageOf(json, "1.6.0"));
        Assert.Equal("https://github.com/GuloLab/SplitScreen/releases/latest", Updates.PageOf("1.6.0/../x"));
    }

    [Fact]
    public async Task RienNEstDemandeSansAccord_PuisUneFoisParJour()
    {
        var config = new AppConfig();
        int saved = 0;
        var github = new GitHub(_ => Text(Release()));
        Task<string?> Start(DateOnly day) => Updates.AtStartAsync(() => config, () => saved++, "1.5.9", day, github);

        Assert.Null(await Start(Monday));
        Assert.Empty(github.Requests);

        config.CheckUpdates = true;
        Assert.Equal("1.6.0", await Start(Monday));
        config = ConfigStore.Parse(ConfigStore.Serialize(config)).Config; // SplitScreen relancé
        Assert.Null(await Start(Monday));
        Assert.Equal(("1.6.0", 1), (config.UpdateFound, saved)); // reste proposée dans les options
        var request = Assert.Single(github.Requests);
        Assert.Equal("https://api.github.com/repos/GuloLab/SplitScreen/releases/latest", request.RequestUri!.AbsoluteUri);
        Assert.Equal(["User-Agent"], request.Headers.Select(h => h.Key));
        Assert.Equal("SplitScreen", request.Headers.UserAgent.ToString());

        Assert.Equal("1.6.0", await Start(Monday.AddDays(1)));
        Assert.Equal(2, github.Requests.Count);
    }

    [Fact]
    public async Task SansConnexion_RienNeSAffiche_EtCoupeePendantLaReponse_ResteCoupee()
    {
        var config = new AppConfig { CheckUpdates = true };
        void Never() => Assert.Fail("rien à enregistrer");
        Assert.Null(await Updates.AtStartAsync(() => config, Never, "1.5.9", Monday, new GitHub(_ => throw new HttpRequestException("x"))));
        Assert.Null(await Updates.AtStartAsync(() => config, Never, "1.5.9", Monday, new GitHub(_ => { config.CheckUpdates = false; return Text(Release()); })));
        Assert.Null(config.UpdateFound);
    }

    [Theory]
    [InlineData("pas du JSON", HttpStatusCode.OK, "JsonReaderException")]
    [InlineData("[]", HttpStatusCode.OK, "InvalidOperationException")]
    [InlineData("{}", HttpStatusCode.OK, "KeyNotFoundException")]
    [InlineData("{}", HttpStatusCode.Forbidden, "HTTP 403")]
    [InlineData("{}", HttpStatusCode.NotFound, "HTTP 404")]
    public async Task MauvaiseReponse_EstExpliquee(string body, HttpStatusCode code, string cause)
    {
        Assert.Contains(cause, (await Assert.ThrowsAsync<UpdateException>(() => Updates.NewerAsync("1.5.9", default, new GitHub(_ => Text(body, code))))).Message);
        Assert.Contains(cause, (await Assert.ThrowsAsync<UpdateException>(() => Updates.DownloadAsync("1.6.0", _ => { }, default, new GitHub(_ => Text(body, code))))).Message);
    }

    [Fact]
    public async Task ReponseSansFin_EstCoupee() =>
        await Assert.ThrowsAsync<UpdateException>(() => Updates.NewerAsync("1.5.9", default, new GitHub(_ => Text(new string(' ', 2 << 20) + Release()))));

    private static GitHub Sends(Func<HttpContent> file) => new(u => u.Host == "api.github.com" ? Text(Release()) : new(HttpStatusCode.OK) { Content = file() });

    [Theory]
    [InlineData("abc", true)]
    [InlineData("abd", false)] // empreinte fausse
    [InlineData("ab", false)]  // coupé
    public async Task SeulLeFichierPublie_EstAccepte(string received, bool accepted)
    {
        var percents = new List<int>();
        Task<MemoryStream> Get() => Updates.DownloadAsync("1.6.0", percents.Add, default, Sends(() => new StringContent(received)));
        if (!accepted) { await Assert.ThrowsAsync<UpdateException>(Get); return; }
        Assert.Equal("abc", Encoding.ASCII.GetString((await Get()).ToArray()));
        Assert.Equal(100, percents[^1]);
    }

    /// <summary>Donne deux octets, puis la connexion tombe ou ne répond plus.</summary>
    private sealed class Broken(Action atStall) : MemoryStream("ab"u8.ToArray())
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            if (Position < Length) return Read(buffer.Span);
            atStall();
            await Task.Delay(Timeout.Infinite, cancel);
            return 0;
        }
    }

    [Fact]
    public async Task Telechargement_CoupeOuAnnule()
    {
        Task Get(Action atStall, CancellationToken cancel) => Updates.DownloadAsync("1.6.0", _ => { }, cancel, Sends(() => new StreamContent(new Broken(atStall))));
        await Assert.ThrowsAsync<UpdateException>(() => Get(() => throw new IOException("coupée"), default));
        using var user = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Get(user.Cancel, user.Token));
    }

    private static MemoryStream Zip(params (string Name, string Text)[] entries)
    {
        var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in entries)
                using (var w = new StreamWriter(archive.CreateEntry(name).Open())) w.Write(text);
        zip.Position = 0;
        return zip;
    }

    private string[] AllFiles() => [.. Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(_root, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    [Fact]
    public void ZipPiege_EstRefuse_SansRienEcrire()
    {
        (string, string)[][] traps =
        [
            [("../SplitScreen.exe", "x")], [(@"..\SplitScreen.exe", "x")], [(@"C:\SplitScreen.exe", "x")], [("dossier/SplitScreen.exe", "x")],
            [("SplitScreen.exe", "x"), ("../autre.exe", "x")], [("SplitScreen.exe", "")], [],
        ];
        foreach (var entries in traps) Assert.Throws<UpdateException>(() => ExeSwap.Extract(Zip(entries), Exe));
        Assert.Throws<UpdateException>(() => ExeSwap.Extract(new MemoryStream(new byte[100]), Exe)); // pas un zip
        Assert.Equal(["app/SplitScreen.exe"], AllFiles());
    }

    [Fact]
    public void Echange_PuisRetourEnArriere()
    {
        File.WriteAllText(Path.Combine(_root, "app", "notes.txt"), "à l'utilisateur");
        using (var file = ExeSwap.Extract(Zip(("SplitScreen.exe", "nouvelle")), Exe))
        {
            if (OperatingSystem.IsWindows()) Assert.Throws<IOException>(() => File.WriteAllText(file.Name, "remplacée")); // gardé jusqu'au lancement
            Assert.Equal("ancienne", File.ReadAllText(Exe)); // rien n'a encore changé
        }
        ExeSwap.Apply(Exe);
        Assert.Equal("nouvelle", File.ReadAllText(Exe));
        ExeSwap.Undo(Exe);
        Assert.Equal("ancienne", File.ReadAllText(Exe));

        ExeSwap.Apply(Exe);
        Assert.True(ExeSwap.CleanUp(Exe));
        Assert.Equal("nouvelle", File.ReadAllText(Exe));
        Assert.Equal(["app/SplitScreen.exe", "app/notes.txt"], AllFiles());
    }

    [Fact]
    public void EchangeImpossible_LaisseLAncienneVersion()
    {
        Assert.Throws<FileNotFoundException>(() => ExeSwap.Apply(Exe)); // la nouvelle a disparu
        Assert.Equal("ancienne", File.ReadAllText(Exe));
        Assert.Equal(["app/SplitScreen.exe"], AllFiles());
    }

    [Fact]
    public void EchangeInterrompu_LAncienneVersionEstToujoursLa()
    {
        ExeSwap.Extract(Zip(("SplitScreen.exe", "nouvelle")), Exe).Dispose();
        Directory.CreateDirectory(ExeSwap.PreviousOf(Exe)); // échoue après la copie, avant l'échange
        Assert.ThrowsAny<Exception>(() => ExeSwap.Apply(Exe));
        Assert.Equal("ancienne", File.ReadAllText(Exe));
        Directory.Delete(ExeSwap.PreviousOf(Exe));
        Assert.True(ExeSwap.CleanUp(Exe));
        Assert.Equal(["app/SplitScreen.exe"], AllFiles());
    }
}
