using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SplitScreen.Core;

namespace SplitScreen.App.Native;

/// <summary>Formats que GDI+ ignore (WebP, HEIC, AVIF), lus par les codecs de Windows ; certains s'installent depuis le Microsoft Store.</summary>
internal static class WicImage
{
    /// <exception cref="COMException">Aucun codec ne reconnaît le fichier.</exception>
    /// <exception cref="InvalidDataException">Image trop grande.</exception>
    public static Bitmap Load(string file) => Read(file, source => Copy(file, source));

    /// <exception cref="COMException">Aucun codec ne reconnaît le fichier.</exception>
    public static (int Width, int Height) Size(string file) => Read(file, source =>
    {
        source.GetSize(out uint w, out uint h);
        return ((int)Math.Min(w, int.MaxValue), (int)Math.Min(h, int.MaxValue));
    });

    private static T Read<T>(string file, Func<ISource, T> read)
    {
        var factory = (IFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("CACAF262-9370-4615-A13B-9F5539DA4C0A"), throwOnError: true)!)!;
        IDecoder? decoder = null;
        ISource? source = null;
        try
        {
            decoder = factory.CreateDecoderFromFilename(file, 0, 0x80000000 /* GENERIC_READ */, 0);
            source = (ISource)decoder.GetFrame(0);
            return read(source);
        }
        finally // sinon le fichier reste ouvert jusqu'au prochain ramasse-miettes
        {
            foreach (var o in new object?[] { source, decoder, factory }) if (o is not null) Marshal.ReleaseComObject(o);
        }
    }

    private static Bitmap Copy(string file, ISource source)
    {
        source.GetSize(out uint w, out uint h);
        if (w == 0 || h == 0 || (long)w * h > WallpaperLogic.MaxPixels) throw new InvalidDataException(L.F("Image trop grande : {0}", file));
        var pbgra = new Guid("6FDDC324-4E03-4BFE-B185-3D77768DC910");
        WICConvertBitmapSource(ref pbgra, source, out var converted);
        var bitmap = new Bitmap((int)w, (int)h, PixelFormat.Format32bppPArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
        try { converted.CopyPixels(0, (uint)data.Stride, (uint)data.Stride * h, data.Scan0); }
        catch { bitmap.UnlockBits(data); bitmap.Dispose(); throw; }
        finally { if (!ReferenceEquals(converted, source)) Marshal.ReleaseComObject(converted); }
        bitmap.UnlockBits(data);
        return bitmap;
    }

    [DllImport("windowscodecs.dll", PreserveSig = false)] private static extern void WICConvertBitmapSource(ref Guid format, ISource from, out ISource to);

    // Méthodes non utilisées : seulement leur place dans la table.
    [ComImport, Guid("EC5EC8A9-C395-4314-9C77-54D7A935FF70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFactory
    {
        IDecoder CreateDecoderFromFilename([MarshalAs(UnmanagedType.LPWStr)] string file, nint vendor, uint access, int options);
    }

    [ComImport, Guid("9EDDE9E7-8DEE-47EA-99DF-E6FAF2ED44BF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDecoder
    {
        void QueryCapability(); void Initialize(); void GetContainerFormat(); void GetDecoderInfo(); void CopyPalette();
        void GetMetadataQueryReader(); void GetPreview(); void GetColorContexts(); void GetThumbnail(); void GetFrameCount();
        [return: MarshalAs(UnmanagedType.IUnknown)] object GetFrame(uint index);
    }

    [ComImport, Guid("00000120-A8F2-4877-BA0A-FD2B6645FB94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISource
    {
        void GetSize(out uint width, out uint height);
        void GetPixelFormat(); void GetResolution(); void CopyPalette();
        void CopyPixels(nint rect, uint stride, uint size, nint buffer);
    }
}
