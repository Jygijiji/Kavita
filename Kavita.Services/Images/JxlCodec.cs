using System;
using System.Diagnostics;
using System.IO;
using Kavita.Models.Entities.Enums;
using NetVips;
using Image = NetVips.Image;

namespace Kavita.Services.Images;

/// <summary>
/// JPEG XL (<c>.jxl</c>) support that does not assume the bundled libvips can read the format.
/// </summary>
/// <remarks>
/// Kavita renders covers through NetVips, whose native libvips build (NetVips.Native) does not ship the
/// <c>jxlload</c>/<c>jxlsave</c> operations. When those operations are missing this class falls back to the
/// libjxl command line tools (<c>djxl</c> to decode, <c>cjxl</c> to encode) if they are installed — on Debian/Ubuntu
/// that is the <c>libjxl-tools</c> package. Set <c>KAVITA_DJXL_PATH</c> / <c>KAVITA_CJXL_PATH</c> to point at specific
/// binaries. Nothing here is required for reading pages: the reader streams the original bytes to the browser.
/// </remarks>
public static class JxlCodec
{
    public const string Extension = ".jxl";

    private static readonly object ProbeLock = new();
    private static string? _decoder;
    private static string? _encoder;
    private static bool _probed;

    /// <summary>djxl, or null when no decoder is available</summary>
    public static string? DecoderPath
    {
        get { Probe(); return _decoder; }
    }

    /// <summary>cjxl, or null when no encoder is available</summary>
    public static string? EncoderPath
    {
        get { Probe(); return _encoder; }
    }

    /// <summary>True when a JXL file can be decoded on this host, natively or through djxl</summary>
    public static bool CanDecode => DecoderPath != null;

    /// <summary>True when a JXL file can be written on this host, natively or through cjxl</summary>
    public static bool CanEncode => EncoderPath != null;

    /// <summary>
    /// Reads the JXL signature from a file header. The extension is never trusted on its own.
    /// </summary>
    public static bool IsJxlFile(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> header = stackalloc byte[12];
            var read = fs.Read(header);
            return IsJxlHeader(header[..read]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// JXL codestream starts 0xFF0A; the container form starts with the 12 byte box <c>00 00 00 0C 4A 58 4C 20 0D 0A 87 0A</c>.
    /// </summary>
    public static bool IsJxlHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 2 && header[0] == 0xFF && header[1] == 0x0A) return true;

        ReadOnlySpan<byte> container = [0x00, 0x00, 0x00, 0x0C, 0x4A, 0x58, 0x4C, 0x20, 0x0D, 0x0A, 0x87, 0x0A];
        return header.Length >= container.Length && header[..container.Length].SequenceEqual(container);
    }

    public static bool IsJxlBuffer(byte[] data) => data.Length >= 2 && IsJxlHeader(data);

    /// <summary>
    /// Sniffs the start of a stream for the JXL signature. A seekable stream is rewound afterwards; a non-seekable
    /// one is left just past the sniffed bytes, so callers must buffer it themselves.
    /// </summary>
    public static bool LooksLikeJxl(Stream stream)
    {
        Span<byte> header = stackalloc byte[12];
        var read = 0;
        while (read < header.Length)
        {
            var chunk = stream.Read(header[read..]);
            if (chunk == 0) break;
            read += chunk;
        }

        if (stream.CanSeek) stream.Position = 0;
        return IsJxlHeader(header[..read]);
    }

    /// <summary>
    /// Opens an image for NetVips, decoding JXL through djxl when the native loader is absent.
    /// </summary>
    /// <returns>The image, or throws <see cref="NotSupportedException"/> when JXL is present but undecodable here</returns>
    public static Image Open(byte[] data)
    {
        try
        {
            return Image.NewFromBuffer(data);
        }
        catch (VipsException) when (IsJxlBuffer(data))
        {
            var png = DecodeToPngBytes(data) ?? throw new NotSupportedException(
                "JPEG XL decoding is unavailable: the bundled libvips has no jxlload and djxl was not found. " +
                "Install libjxl-tools or set KAVITA_DJXL_PATH.");
            return Image.NewFromBuffer(png);
        }
    }

    /// <summary><see cref="Open(byte[])"/> for a path</summary>
    public static Image Open(string path)
    {
        try
        {
            return Image.NewFromFile(path);
        }
        catch (VipsException) when (IsJxlFile(path))
        {
            var png = DecodeFileToPngBytes(path) ?? throw new NotSupportedException(
                "JPEG XL decoding is unavailable: the bundled libvips has no jxlload and djxl was not found. " +
                "Install libjxl-tools or set KAVITA_DJXL_PATH.");
            return Image.NewFromBuffer(png);
        }
    }

    /// <summary>Decodes JXL bytes to PNG bytes through djxl, or null when no decoder is available</summary>
    public static byte[]? DecodeToPngBytes(byte[] jxl)
    {
        var tool = DecoderPath;
        if (tool == null) return null;

        var tmpIn = Path.Join(Path.GetTempPath(), $"kavita-{Guid.NewGuid():N}.jxl");
        var tmpOut = Path.Join(Path.GetTempPath(), $"kavita-{Guid.NewGuid():N}.png");

        try
        {
            File.WriteAllBytes(tmpIn, jxl);
            return RunDecoder(tool, tmpIn, tmpOut) ? File.ReadAllBytes(tmpOut) : null;
        }
        finally
        {
            DeleteQuietly(tmpIn);
            DeleteQuietly(tmpOut);
        }
    }

    /// <summary>Decodes a JXL file to PNG bytes through djxl, or null when no decoder is available</summary>
    public static byte[]? DecodeFileToPngBytes(string path)
    {
        try
        {
            return DecodeToPngBytes(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Size of a JXL image, decoded through djxl when libvips cannot read it</summary>
    public static bool TryGetSize(string path, out int width, out int height)
    {
        width = height = 0;
        var png = DecodeFileToPngBytes(path);
        if (png == null) return false;

        try
        {
            using var image = Image.NewFromBuffer(png, access: Enums.Access.Sequential);
            width = image.Width;
            height = image.Height;
            return true;
        }
        catch (VipsException)
        {
            return false;
        }
    }

    /// <summary>
    /// Writes <paramref name="output"/> as JXL. Uses the native jxlsave when libvips has it, otherwise PNG bytes
    /// straight into cjxl — lossless either way, since the source pixels are what they are.
    /// </summary>
    public static void Save(Image output, string targetPath)
    {
        try
        {
            output.Jxlsave(targetPath);
            return;
        }
        catch (VipsException) when (EncoderPath != null)
        {
            // Fall through to cjxl
        }

        var tool = EncoderPath ?? throw new NotSupportedException(
            "JPEG XL encoding is unavailable: the bundled libvips has no jxlsave and cjxl was not found. " +
            "Install libjxl-tools or set KAVITA_CJXL_PATH.");

        var tmpPng = Path.Join(Path.GetTempPath(), $"kavita-{Guid.NewGuid():N}.png");
        try
        {
            output.Pngsave(tmpPng);
            if (!RunProcess(tool, ["-d", "0", "-e", "7", tmpPng, targetPath], targetPath, out var error))
            {
                throw new InvalidOperationException($"cjxl failed to encode the image: {error}");
            }
        }
        finally
        {
            DeleteQuietly(tmpPng);
        }
    }

    private static bool RunDecoder(string tool, string input, string output)
        => RunProcess(tool, [input, output], output, out _);

    private static bool RunProcess(string tool, string[] arguments, string expectedOutput, out string error)
    {
        error = string.Empty;
        try
        {
            var psi = new ProcessStartInfo(tool)
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in arguments) psi.ArgumentList.Add(a);

            using var process = Process.Start(psi);
            if (process == null)
            {
                error = $"{Path.GetFileName(tool)} could not be started";
                return false;
            }

            // Drain both pipes so a chatty encoder cannot block on a full buffer
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(120_000))
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { /* already gone */ }
                error = $"{Path.GetFileName(tool)} timed out after 120s";
                return false;
            }

            if (process.ExitCode == 0 && File.Exists(expectedOutput) && new FileInfo(expectedOutput).Length > 0) return true;

            error = $"exit {process.ExitCode}: {stderr.GetAwaiter().GetResult().Trim()} {stdout.GetAwaiter().GetResult().Trim()}".Trim();
            return false;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void Probe()
    {
        if (_probed) return;
        lock (ProbeLock)
        {
            if (_probed) return;
            _decoder = Resolve("KAVITA_DJXL_PATH", "djxl");
            _encoder = Resolve("KAVITA_CJXL_PATH", "cjxl");
            _probed = true;
        }
    }

    private static string? Resolve(string environmentVariable, string binary)
    {
        var configured = Environment.GetEnvironmentVariable(environmentVariable);
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;

        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Join(dir, binary);
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp file is not worth failing a cover write over
        }
    }
}
