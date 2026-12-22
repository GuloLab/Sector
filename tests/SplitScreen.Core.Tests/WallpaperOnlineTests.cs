using System.Net;
using SplitScreen.Core;

namespace SplitScreen.Core.Tests;

public class WallpaperOnlineTests
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2];
    private const string Hd = "https://assets.science.nasa.gov/a.jpg";

    private sealed class Server(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Asked.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(answer(request.RequestUri));
        }
    }

    private static HttpResponseMessage Bytes(byte[] data, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new ByteArrayContent(data) };
    private static byte[] Utf8(string text) => System.Text.Encoding.UTF8.GetBytes(text);
    private static string Day(string type, string hd, string title = "T") => $$"""{"title":"{{title}}","media_type":"{{type}}","copyright":"<a href='x'>Ann &amp;\n Bob</a>","hdurl":"{{hd}}"}""";

    [Theory]
    [InlineData("https://exemple.fr/a.jpg", "https://exemple.fr/a.jpg")]
    [InlineData(" HTTPS://Exemple.fr:8443/a b.jpg?x=1 ", "https://exemple.fr:8443/a%20b.jpg?x=1")]
    [InlineData("http://exemple.fr/a.jpg", null)]
    [InlineData("https://moi:secret@exemple.fr/a.jpg", null)]
    [InlineData("file:///C:/a.jpg", null)]
    [InlineData(@"\\pirate\part\a.jpg", null)]
    [InlineData("exemple.fr/a.jpg", null)]
    [InlineData("https://", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Adresse_HttpsSeul(string? text, string? expected) => Assert.Equal(expected, WallpaperOnline.Address(text));

    [Fact]
    public async Task Nasa_ImageLaPlusRecente_UnJourDeVideoEstPasse()
    {
        var server = new Server(u => Bytes(u.Host == "science.nasa.gov" ? Utf8($"[{Day("video", "https://assets.science.nasa.gov/v.png")},{Day("image", Hd, "Le <b>Soleil</b>")},{Day("image", "https://assets.science.nasa.gov/b.jpg")}]") : Jpeg));
        var image = await WallpaperOnline.GetAsync("nasa", default, server);
        Assert.Equal((".jpg", "Le Soleil", "Ann & Bob"), (image.Extension, image.Title, image.Credit));
        Assert.Equal(2, server.Asked.Count);
        Assert.Equal(Hd, server.Asked[1]);
    }

    [Theory]
    [InlineData("pas du json")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("[1]")]
    [InlineData("""[{"media_type":"image"}]""")]
    [InlineData("""[{"media_type":"image","hdurl":"https://pirate.fr/a.jpg"}]""")]
    [InlineData("""[{"media_type":"image","hdurl":"https://piratenasa.gov/a.jpg"}]""")]
    [InlineData("""[{"media_type":"image","hdurl":"http://assets.science.nasa.gov/a.jpg"}]""")]
    public async Task Nasa_ReponseInattendue_AucuneAutreConnexion(string json)
    {
        var server = new Server(_ => Bytes(Utf8(json)));
        Assert.True((await Assert.ThrowsAsync<WallpaperOnlineException>(() => WallpaperOnline.GetAsync("nasa", default, server))).Answered);
        Assert.Single(server.Asked);
    }

    [Fact]
    public async Task Echecs_ReponseOuSilence()
    {
        async Task<bool> Answered(Func<Uri, HttpResponseMessage> answer) =>
            (await Assert.ThrowsAsync<WallpaperOnlineException>(() => WallpaperOnline.GetAsync("https://exemple.fr/a.jpg", default, new Server(answer)))).Answered;
        Assert.True(await Answered(_ => Bytes([], HttpStatusCode.NotFound)));
        Assert.True(await Answered(_ => Bytes(Utf8("<html>")))); // une page, pas une image
        Assert.True(await Answered(_ => Bytes(new byte[(50 << 20) + 1])));
        Assert.False(await Answered(_ => throw new HttpRequestException(HttpRequestError.NameResolutionError)));
        Assert.False(await Answered(_ => throw new TaskCanceledException()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WallpaperOnline.GetAsync("https://exemple.fr/a.jpg", new(true), new Server(_ => throw new TaskCanceledException())));
    }

    [Fact]
    public void Format_SelonLeContenu()
    {
        Assert.Equal(".jpg", WallpaperOnline.Extension(Jpeg));
        Assert.Equal(".png", WallpaperOnline.Extension([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0]));
        Assert.Equal(".webp", WallpaperOnline.Extension("RIFF1234WEBPVP8 "u8));
        foreach (var other in new[] { "", "GIF89a", "BM", "RIFF1234WAVEfmt ", "<svg xmlns=", "MZ" }) Assert.Null(WallpaperOnline.Extension(Utf8(other)));
    }

    [Fact]
    public void Texte_SansBaliseNiSautDeLigne()
    {
        Assert.Equal("a <b> c", WallpaperOnline.Plain("<p onclick='x'>a\r\n &lt;b&gt;\u202E\t c</p>"));
        Assert.Equal(151, WallpaperOnline.Plain(new string('x', 5000)).Length);
    }

    [Fact]
    public void Jour_ChangeA6HeuresUtc()
    {
        DateTimeOffset At(int day, int hour) => new(2026, 12, day, hour, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateOnly(2026, 12, 21), WallpaperOnline.Day(At(22, 5)));
        Assert.Equal(new DateOnly(2026, 12, 22), WallpaperOnline.Day(At(22, 6).ToOffset(TimeSpan.FromHours(-10))));
        Assert.Equal(At(22, 6), WallpaperOnline.NextDay(At(22, 5)));
        Assert.Equal(At(23, 6), WallpaperOnline.NextDay(At(22, 6)));
    }

    [Theory]
    [InlineData(WallpaperSource.Web)]
    [InlineData(WallpaperSource.Nasa)]
    public void Import_NeConnecteJamais(WallpaperSource source)
    {
        var p = new WallpaperProfile { Name = "x", Surfaces = { new() { Source = source, Address = "https://exemple.fr/a.jpg?code=secret", Files = [@"C:\ancienne.jpg"] } } };
        Assert.DoesNotContain("exemple.fr", WallpaperLogic.Export(p));
        Assert.Equal("https://exemple.fr/a.jpg?code=secret", p.Surfaces[0].Address);
        foreach (var json in new[] { WallpaperLogic.Export(p), System.Text.Json.JsonSerializer.Serialize(p, ConfigStore.Json) })
        {
            var s = WallpaperLogic.Import(json)!.Surfaces[0];
            Assert.Null(WallpaperOnline.KeyOf(s));
            Assert.Equal("", s.Address);
            Assert.Equal(WallpaperSource.Image, s.Source);
        }
    }
}
