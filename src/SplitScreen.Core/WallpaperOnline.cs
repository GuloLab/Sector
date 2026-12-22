using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SplitScreen.Core;

/// <summary>Son message s'affiche tel quel.</summary>
/// <param name="answered">Le serveur a répondu : rien ne lui est redemandé avant le lendemain.</param>
public sealed class WallpaperOnlineException(string message, bool answered, Exception? cause = null) : Exception(message, cause)
{
    public bool Answered => answered;
}

/// <param name="Extension">Déduite du contenu, jamais de l'adresse ni de la réponse.</param>
/// <param name="Title">Texte simple, comme <paramref name="Credit"/>.</param>
public sealed record OnlineImage(byte[] Data, string Extension, string Title, string Credit);

/// <summary>
/// Images de fond prises sur Internet : une adresse choisie par l'utilisateur, ou l'image astronomique du jour de la NASA.
/// Avec <see cref="Updates"/>, seul code réseau de SplitScreen. HTTPS seul, taille bornée, contenu non fiable.
/// </summary>
public static partial class WallpaperOnline
{
    private const string Nasa = "nasa";
    // Remplace api.nasa.gov/planetary/apod, retiré en 2026. Plusieurs jours en une demande : certains n'ont qu'une vidéo.
    private const string NasaList = "https://science.nasa.gov/wp-json/wp/v2/apod-basic?per_page=7&_fields=title,media_type,copyright,hdurl";
    private const int MaxImage = 50 << 20;

    public static bool IsOnline(WallpaperSurface s) => s.Source is WallpaperSource.Web or WallpaperSource.Nasa;

    /// <summary>Ce qui est demandé au réseau pour cette surface ; null : rien.</summary>
    public static string? KeyOf(WallpaperSurface s) => s.Source switch { WallpaperSource.Nasa => Nasa, WallpaperSource.Web => Address(s.Address), _ => null };

    /// <summary>Adresse sous sa forme normale ; null si elle n'est pas en HTTPS ou contient un mot de passe.</summary>
    public static string? Address(string? text) =>
        text is { Length: <= 2000 } && Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && uri is { Scheme: "https", UserInfo: "", Host.Length: > 0 } ? uri.AbsoluteUri : null;

    /// <summary>Jour d'une demande : une seule par jour. Il commence à 6 h UTC, quand la NASA a publié sa nouvelle image.</summary>
    public static DateOnly Day(DateTimeOffset now) => DateOnly.FromDateTime(now.UtcDateTime.AddHours(-6));

    /// <summary>Début du jour suivant.</summary>
    public static DateTimeOffset NextDay(DateTimeOffset now) => new(Day(now).AddDays(1).ToDateTime(new(6, 0)), TimeSpan.Zero);

    /// <param name="key">Donnée par <see cref="KeyOf"/>.</param>
    /// <exception cref="WallpaperOnlineException" />
    /// <exception cref="OperationCanceledException" />
    public static async Task<OnlineImage> GetAsync(string key, CancellationToken cancel, HttpMessageHandler? handler = null)
    {
        // Ni cookie ni identité Windows ; une redirection de HTTPS vers HTTP est refusée par .NET.
        using var client = new HttpClient(handler ?? new HttpClientHandler { UseCookies = false, MaxAutomaticRedirections = 5 }) { Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = MaxImage };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SplitScreen");
        if (key != Nasa) return Image(await Read(client, key, cancel), new Uri(key).Host, "");
        var (address, title, credit) = Latest(await Read(client, NasaList, cancel));
        return Image(await Read(client, address, cancel), title, credit);
    }

    private static async Task<byte[]> Read(HttpClient client, string address, CancellationToken cancel)
    {
        try { return await client.GetByteArrayAsync(address, cancel); }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            cancel.ThrowIfCancellationRequested();
            string host = new Uri(address).Host;
            throw e switch
            {
                HttpRequestException { StatusCode: { } code } => new WallpaperOnlineException(L.F("{0} a refusé la demande (HTTP {1}). Prochain essai demain.", host, (int)code), true, e),
                HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded } => new(L.T("Cette image dépasse 50 Mo."), true, e),
                _ => new(L.F("{0} n'a pas répondu ({1}). Nouvel essai dans une demi-heure.", host, e is HttpRequestException web ? web.HttpRequestError : e.GetType().Name), false, e),
            };
        }
    }

    /// <summary>Image la plus récente de la liste de la NASA.</summary>
    internal static (string Address, string Title, string Credit) Latest(byte[] json)
    {
        Exception? cause = null;
        try
        {
            using var list = JsonDocument.Parse(json);
            string Text(JsonElement day, string name) => day.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            foreach (var day in list.RootElement.EnumerateArray())
                if (Text(day, "media_type") == "image" && Address(Text(day, "hdurl")) is { } address && new Uri(address).Host.EndsWith(".nasa.gov", StringComparison.Ordinal))
                    return (address, Plain(Text(day, "title")), Plain(Text(day, "copyright")));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { cause = e; }
        throw new WallpaperOnlineException(L.T("La réponse de la NASA ne contient pas d'image. Prochain essai demain."), true, cause);
    }

    private static OnlineImage Image(byte[] data, string title, string credit) => new(data, Extension(data)
        ?? throw new WallpaperOnlineException(L.T("Cette adresse ne donne pas une image JPEG, PNG ou WebP."), true), title, credit);

    /// <summary>Trois formats seulement : chaque décodeur de plus est exposé à un fichier venu d'ailleurs.</summary>
    internal static string? Extension(ReadOnlySpan<byte> data) =>
        data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? ".jpg"
        : data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? ".png"
        : data.Length > 12 && data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8) ? ".webp" : null;

    /// <summary>Retire les balises, puis tout ce qui ne tient pas sur une ligne.</summary>
    internal static string Plain(string html)
    {
        var text = Blank().Replace(WebUtility.HtmlDecode(Tag().Replace(html, "")), " ").Trim();
        return text.Length > 150 ? text[..150].TrimEnd() + "…" : text;
    }

    [GeneratedRegex("<[^>]*>")] private static partial Regex Tag();
    [GeneratedRegex(@"[\s\p{C}]+")] private static partial Regex Blank();
}
