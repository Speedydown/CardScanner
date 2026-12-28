using Android.Graphics;
using Android.Media;
using CardScanner.App.Services;
using MauiPermissionException = Microsoft.Maui.ApplicationModel.PermissionException;

namespace CardScanner.App.Maui;

/// <summary>
/// Foto's via MediaPicker (camera of galerij), verkleind tot een lange zijde van ±1600 px en als JPEG gecomprimeerd,
/// met de EXIF-oriëntatie in de pixels verwerkt (de server en Claude zien de kaart dan rechtop).
/// </summary>
public sealed class AndroidPhotoService : IPhotoService
{
    public bool IsCameraAvailable => MediaPicker.Default.IsCaptureSupported;

#if DEBUG
    public bool IsGalleryChoiceAllowed => true;
#else
    public bool IsGalleryChoiceAllowed => false;
#endif

    public async Task<PhotoFile?> CaptureAsync()
    {
        if (await Permissions.RequestAsync<Permissions.Camera>() != PermissionStatus.Granted)
        {
            throw new PhotoPermissionException("Geen toestemming voor de camera.");
        }

        return await ProcessAsync(await PickerAsync(() => MediaPicker.Default.CapturePhotoAsync()));
    }

    public async Task<PhotoFile?> PickAsync() =>
        await ProcessAsync(await PickerAsync(async () =>
            (await MediaPicker.Default.PickPhotosAsync(new MediaPickerOptions { SelectionLimit = 1, Title = "Kies een foto van de kaart" }))
                ?.FirstOrDefault()));

    /// <summary>Herstelde foto's die al zijn opgehaald toen een vastgelopen camera-actie werd opgeruimd.</summary>
    private readonly List<PhotoFile> _recovered = [];

    public async Task<IReadOnlyList<PhotoFile>> RecoverAsync()
    {
        var photos = new List<PhotoFile>(_recovered);
        _recovered.Clear();
        try
        {
            foreach (var result in await MediaPicker.GetRecoveredMediaPickerResultsAsync())
            {
                if (result.Kind != RecoveredMediaPickerResultKind.CaptureVideo && !result.Kind.ToString().Contains("Video"))
                {
                    foreach (var file in result.Files)
                    {
                        try
                        {
                            if (await ProcessAsync(file) is { } photo)
                            {
                                photos.Add(photo);
                            }
                        }
                        catch (Exception ex)
                        {
                            Android.Util.Log.Warn("CardScanner", $"Herstelde foto onleesbaar: {ex.Message}");
                        }
                    }
                }

                await MediaPicker.ClearRecoveredMediaPickerResultAsync(result.Id);
            }
        }
        catch (Exception ex)
        {
            Android.Util.Log.Warn("CardScanner", $"MediaPicker-herstel mislukt: {ex.Message}");
        }

        return photos;
    }

    private async Task<FileResult?> PickerAsync(Func<Task<FileResult?>> picker)
    {
        try
        {
            try
            {
                return await picker();
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("pending", StringComparison.OrdinalIgnoreCase))
            {
                // Android sloot de app terwijl de camera openstond en MAUI wacht nog op een AndroidX-replay die niet
                // meer komt: dan weigert elke nieuwe foto. Herstelde foto's bewaren, de hangende actie opruimen en
                // het nog één keer proberen.
                Android.Util.Log.Warn("CardScanner", $"Vastgelopen MediaPicker-actie opruimen: {ex.Message}");
                _recovered.AddRange(await RecoverAsync());
                await MediaPicker.DiscardPendingMediaPickerOperationAsync();
                return await picker();
            }
        }
        catch (MauiPermissionException ex)
        {
            throw new PhotoPermissionException(ex.Message, ex);
        }
    }

    private static async Task<PhotoFile?> ProcessAsync(FileResult? file)
    {
        if (file is null)
        {
            return null; // geannuleerd
        }

        byte[] original;
        await using (var stream = await file.OpenReadAsync())
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            original = buffer.ToArray();
        }

        // Decoderen en schalen buiten de UI-thread.
        var jpeg = await Task.Run(() => ResizeToJpeg(original));
        var path = System.IO.Path.Combine(FileSystem.CacheDirectory, $"scan-{Guid.NewGuid():N}.jpg");
        await File.WriteAllBytesAsync(path, jpeg);
        return new PhotoFile(path, jpeg);
    }

    /// <summary>Verkleint tot <see cref="PhotoSizing.MaxLongSide"/>, past de EXIF-oriëntatie toe en geeft JPEG-bytes.</summary>
    public static byte[] ResizeToJpeg(byte[] original)
    {
        var orientation = 1;
        try
        {
            using var exifStream = new MemoryStream(original);
            orientation = new ExifInterface(exifStream).GetAttributeInt(ExifInterface.TagOrientation, 1);
        }
        catch (Java.IO.IOException)
        {
            // Geen (leesbare) EXIF, bv. een PNG: niets te draaien.
        }

        var bounds = new BitmapFactory.Options { InJustDecodeBounds = true };
        BitmapFactory.DecodeByteArray(original, 0, original.Length, bounds);
        if (bounds.OutWidth <= 0 || bounds.OutHeight <= 0)
        {
            throw new InvalidOperationException("Dit bestand is geen leesbare foto.");
        }

        var options = new BitmapFactory.Options { InSampleSize = PhotoSizing.SampleSize(bounds.OutWidth, bounds.OutHeight) };
        var decoded = BitmapFactory.DecodeByteArray(original, 0, original.Length, options)
            ?? throw new InvalidOperationException("De foto kon niet worden gelezen.");
        Bitmap? transformed = null;
        try
        {
            var (width, height) = PhotoSizing.Fit(decoded.Width, decoded.Height);
            var (rotate, flip) = PhotoSizing.ExifTransform(orientation);
            using var matrix = new Matrix();
            matrix.PostScale((float)width / decoded.Width, (float)height / decoded.Height);
            if (rotate != 0)
            {
                matrix.PostRotate(rotate);
            }

            if (flip)
            {
                matrix.PostScale(-1, 1);
            }

            transformed = Bitmap.CreateBitmap(decoded, 0, 0, decoded.Width, decoded.Height, matrix, filter: true);
            using var output = new MemoryStream();
            if (!transformed.Compress(Bitmap.CompressFormat.Jpeg!, PhotoSizing.JpegQuality, output))
            {
                throw new InvalidOperationException("De foto kon niet als JPEG worden opgeslagen.");
            }

            return output.ToArray();
        }
        finally
        {
            if (transformed is not null && !ReferenceEquals(transformed, decoded))
            {
                transformed.Recycle();
                transformed.Dispose();
            }

            decoded.Recycle();
            decoded.Dispose();
        }
    }
}
