using System;
using System.IO;
using MimeTypes;

namespace Kavita.Server.Extensions;

/// <summary>
/// Content types for the formats Kavita serves but the <c>MimeTypes</c> package does not know.
/// </summary>
public static class ImageMimeTypes
{
    /// <summary>
    /// Resolves a file's content type, correcting the formats the MimeTypes package has no entry for.
    /// </summary>
    /// <remarks>
    /// The package predates JPEG XL and answers <c>application/octet-stream</c> for <c>.jxl</c>. Browsers will not
    /// render that inside an img tag when nosniff is set, so a JXL page would arrive intact and still show nothing.
    /// </remarks>
    public static string ForPath(string path)
    {
        var extension = Path.GetExtension(path);
        if (extension.Equals(".jxl", StringComparison.OrdinalIgnoreCase)) return "image/jxl";

        return MimeTypeMap.GetMimeType(extension);
    }
}
