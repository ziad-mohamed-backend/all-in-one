using System.Diagnostics;

namespace AllInOne.Web.Services;

public sealed class MediaCompressor
{
    public async Task<CompressedMedia> CompressAsync(string inputPath, string fileName, string contentType, CancellationToken cancellationToken = default)
    {
        var kind = DetectKind(fileName, contentType);
        if (kind == "file")
        {
            return new CompressedMedia(inputPath, fileName, contentType, kind, new FileInfo(inputPath).Length, OwnsFile: false);
        }

        var outputExt = kind switch
        {
            "image" => ".jpg",
            "video" => ".mp4",
            "audio" => ".mp3",
            _ => Path.GetExtension(fileName)
        };
        var outputPath = Path.Combine(Path.GetTempPath(), $"expertex-{Guid.NewGuid():N}{outputExt}");
        var args = kind switch
        {
            "image" => $"-y -i \"{inputPath}\" -vf \"scale='min(1600,iw)':-2\" -q:v 7 -update 1 \"{outputPath}\"",
            "video" => $"-y -i \"{inputPath}\" -vf \"scale='min(1280,iw)':-2\" -c:v libx264 -preset veryfast -crf 28 -c:a aac -b:a 96k -movflags +faststart \"{outputPath}\"",
            "audio" => $"-y -i \"{inputPath}\" -vn -c:a libmp3lame -b:a 96k \"{outputPath}\"",
            _ => throw new InvalidOperationException("Unsupported media type.")
        };

        var start = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            Arguments = args,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg could not start.");
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var error = await errorTask;

        if (process.ExitCode != 0 || !File.Exists(outputPath))
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error)
                ? "ffmpeg could not compress this file."
                : "ffmpeg could not compress this file.");
        }

        var outputName = Path.GetFileNameWithoutExtension(fileName) + outputExt;
        var outputType = kind switch
        {
            "image" => "image/jpeg",
            "video" => "video/mp4",
            "audio" => "audio/mpeg",
            _ => contentType
        };

        return new CompressedMedia(outputPath, outputName, outputType, kind, new FileInfo(outputPath).Length, OwnsFile: true);
    }

    public static string DetectKind(string fileName, string contentType)
    {
        var type = contentType ?? "";
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp")
        {
            return "image";
        }

        if (type.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
            || ext is ".mp3" or ".wav" or ".m4a" or ".aac" or ".ogg"
            || fileName.Contains("Audio clip", StringComparison.OrdinalIgnoreCase))
        {
            return "audio";
        }

        if (type.StartsWith("video/", StringComparison.OrdinalIgnoreCase) || ext is ".mp4" or ".mov" or ".webm" or ".mkv" or ".avi")
        {
            return "video";
        }

        return "file";
    }
}

public sealed record CompressedMedia(
    string Path,
    string FileName,
    string ContentType,
    string Kind,
    long Size,
    bool OwnsFile);
