using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SplitScreen.Core;

/// <summary>Son message s'affiche tel quel.</summary>
public sealed class UpdateException(string message, Exception? cause = null) : Exception(message, cause);

/// <param name="Sha256">Empreinte calculée par GitHub à la publication, en minuscules.</param>
public sealed record Package(string Address, int Size, string Sha256);

/// <summary>Versions de SplitScreen publiées sur GitHub : les chercher, puis télécharger celle que l'utilisateur accepte.
/// Avec <see cref="WallpaperOnline"/>, seul code réseau de SplitScreen.</summary>
public static partial class Updates
{
    private const string Page = "https://github.com/GuloLab/SplitScreen/releases";
    private const string Api = "https://api.github.com/repos/GuloLab/SplitScreen/releases";
    private const int MaxAnswer = 1 << 20, MaxPackage = 200 << 20;

    public static string PageOf(string? version) => IsVersion(version) ? $"{Page}/tag/v{version}" : $"{Page}/latest";

    /// <summary>Seule cette forme est admise : le numéro finit dans une adresse.</summary>
    public static bool IsVersion(string? text) => text is not null && Number().IsMatch(text);

    public static bool IsNewer(string? version, string current) => IsVersion(version) && Version.Parse(version!) > Version.Parse(current);

    /// <returns>La version plus récente, ou null si <paramref name="current"/> est la dernière.</returns>
    /// <exception cref="UpdateException" />
    public static async Task<string?> NewerAsync(string current, CancellationToken cancel = default, HttpMessageHandler? handler = null)
    {
        using var client = Client(handler);
        return await Network(async () => Newer(await client.GetStringAsync($"{Api}/latest", cancel), current), cancel);
    }

    /// <summary>Vérification du démarrage : au plus une réponse par jour, rien à l'écran en cas d'échec. L'appelant
    /// enregistre la configuration si <paramref name="saved"/> est appelé.</summary>
    /// <returns>La version plus récente qui vient d'être trouvée.</returns>
    public static async Task<string?> AtStartAsync(Func<AppConfig> config, Action saved, string current, DateOnly today, HttpMessageHandler? handler = null)
    {
        if (!config().CheckUpdates || config().UpdateChecked == today) return null;
        try
        {
            string? newer = await NewerAsync(current, default, handler);
            if (config() is not { CheckUpdates: true } now) return null; // coupée pendant la réponse
            (now.UpdateChecked, now.UpdateFound) = (today, newer);
            saved();
            return newer;
        }
        catch (UpdateException) { return null; }
    }

    /// <summary>Télécharge le zip en mémoire : contrôlé là, il ne peut plus être remplacé avant d'être ouvert.</summary>
    /// <exception cref="UpdateException" />
    /// <exception cref="OperationCanceledException" />
    public static async Task<MemoryStream> DownloadAsync(string version, Action<int> percent, CancellationToken cancel, HttpMessageHandler? handler = null)
    {
        if (!IsVersion(version)) throw new UpdateException(L.T("Cette version n'a pas de fichier à installer."));
        using var client = Client(handler);
        var package = await Network(async () => PackageOf(await client.GetStringAsync($"{Api}/tags/v{version}", cancel), version), cancel)
            ?? throw new UpdateException(L.T("Cette version n'a pas de fichier à installer."));
        using var response = await Network(() => client.GetAsync(package.Address, HttpCompletionOption.ResponseHeadersRead, cancel), cancel);
        await using var source = await Network(async () => await response.EnsureSuccessStatusCode().Content.ReadAsStreamAsync(cancel), cancel);
        var file = new byte[package.Size];
        var (done, shown) = (0, -1);
        while (done < file.Length)
        {
            using var silent = CancellationTokenSource.CreateLinkedTokenSource(cancel); // une connexion lente continue, une connexion morte s'arrête
            silent.CancelAfter(TimeSpan.FromSeconds(60));
            int read = await Network(async () => await source.ReadAsync(file.AsMemory(done), silent.Token), cancel);
            if (read == 0) break;
            done += read;
            if ((int)(done * 100L / file.Length) is var now && now != shown) percent(shown = now);
        }
        // Jamais plus que la taille annoncée n'est lu ; l'empreinte décide du reste.
        if (done != file.Length || !SHA256.HashData(file).AsSpan().SequenceEqual(Convert.FromHexString(package.Sha256)))
            throw new UpdateException(L.T("Le fichier reçu est incomplet ou abîmé. Rien n'a été installé."));
        return new(file, writable: false);
    }

    private static HttpClient Client(HttpMessageHandler? handler)
    {
        var client = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = MaxAnswer };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SplitScreen"); // exigé par GitHub ; la version installée n'est pas envoyée
        return client;
    }

    private static async Task<T> Network<T>(Func<Task<T>> read, CancellationToken cancel)
    {
        try { return await read(); }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or JsonException
            or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            cancel.ThrowIfCancellationRequested();
            // Les phrases de .NET ne suivent pas la langue choisie : le code suffit pour comprendre ou signaler le problème.
            string cause = e is HttpRequestException web ? web.StatusCode is { } code ? $"HTTP {(int)code}" : web.HttpRequestError.ToString() : e.GetType().Name;
            throw new UpdateException(L.F("GitHub n'a pas répondu ({0}). Vérifiez la connexion, ou réessayez plus tard.", cause), e);
        }
    }

    private static bool IsPublished(JsonElement release) =>
        !release.GetProperty("draft").GetBoolean() && !release.GetProperty("prerelease").GetBoolean();

    internal static string? Newer(string json, string current)
    {
        using var release = JsonDocument.Parse(json);
        string tag = release.RootElement.GetProperty("tag_name").GetString() ?? "";
        return IsPublished(release.RootElement) && tag.StartsWith('v') && IsNewer(tag[1..], current) ? tag[1..] : null;
    }

    internal static Package? PackageOf(string json, string version)
    {
        using var release = JsonDocument.Parse(json);
        var (tag, file) = ($"v{version}", $"SplitScreen-{version}-win-x64-portable.zip");
        if (!IsVersion(version) || release.RootElement.GetProperty("tag_name").GetString() != tag || !IsPublished(release.RootElement)) return null;
        foreach (var asset in release.RootElement.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != file) continue;
            var (size, digest) = (asset.GetProperty("size").GetInt64(), asset.GetProperty("digest").GetString() ?? "");
            // L'adresse est construite ici, jamais reprise de la réponse.
            return size is > 0 and <= MaxPackage && Digest().IsMatch(digest) ? new($"{Page}/download/{tag}/{file}", (int)size, digest[7..]) : null;
        }
        return null;
    }

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z")]
    private static partial Regex Digest();

    [GeneratedRegex(@"\A[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}\z")]
    private static partial Regex Number();
}

/// <summary>
/// Remplacement de l'exécutable, le seul fichier du zip. La nouvelle version est posée à côté de l'application, puis échangée
/// avec elle une fois l'application fermée ; l'ancienne reste là jusqu'au démarrage réussi de la nouvelle.
/// </summary>
public static class ExeSwap
{
    public const string Entry = "SplitScreen.exe";
    private const long MaxExe = 400 << 20;

    public static string NextOf(string exe) => Path.ChangeExtension(exe, ".update.exe");
    public static string PreviousOf(string exe) => Path.ChangeExtension(exe, ".previous.exe");
    private static string ReadyOf(string exe) => Path.ChangeExtension(exe, ".ready.exe");

    /// <summary>Pose la nouvelle version à côté de <paramref name="exe"/>. Aucun nom lu dans le zip ne devient un chemin : une
    /// entrée qui n'est pas exactement <see cref="Entry"/> fait refuser le zip.</summary>
    /// <returns>Le fichier posé, gardé ouvert : personne ne peut le remplacer avant son lancement.</returns>
    /// <exception cref="UpdateException" />
    /// <exception cref="IOException">Ou UnauthorizedAccessException : dossier protégé, disque plein.</exception>
    public static FileStream Extract(Stream zip, string exe)
    {
        var damaged = new UpdateException(L.T("Le fichier reçu est incomplet ou abîmé. Rien n'a été installé."));
        try
        {
            using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
            if (archive.Entries is not [{ FullName: Entry, Length: > 0 and <= MaxExe } entry]) throw damaged;
            byte[] written;
            using (var target = new FileStream(NextOf(exe), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                using (var source = entry.Open()) source.CopyTo(target); // ne rend jamais plus que la taille annoncée
                target.Position = 0;
                written = SHA256.HashData(target);
            }
            var file = new FileStream(NextOf(exe), FileMode.Open, FileAccess.Read, FileShare.Read);
            if (SHA256.HashData(file).AsSpan().SequenceEqual(written)) return file;
            file.Dispose();
            throw damaged;
        }
        catch (InvalidDataException) { throw damaged; }
    }

    /// <summary>Met la nouvelle version en place ; l'ancienne est gardée. En cas d'échec, rien n'a changé.</summary>
    public static void Apply(string exe)
    {
        // Copié et non déplacé : le programme qui fait l'échange est ce fichier même. La copie, longue, se fait à côté : une
        // coupure à ce moment laisse l'ancienne version en place. Restent deux renommages, instantanés.
        File.Copy(NextOf(exe), ReadyOf(exe), overwrite: true);
        File.Move(exe, PreviousOf(exe), overwrite: true);
        try { File.Move(ReadyOf(exe), exe); }
        catch { Undo(exe); throw; }
    }

    /// <summary>Remet l'ancienne version.</summary>
    public static void Undo(string exe) => File.Move(PreviousOf(exe), exe, overwrite: true);

    /// <summary>Efface les fichiers de l'échange. Faux si l'un d'eux sert encore.</summary>
    public static bool CleanUp(string exe)
    {
        try { File.Delete(NextOf(exe)); File.Delete(ReadyOf(exe)); File.Delete(PreviousOf(exe)); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
