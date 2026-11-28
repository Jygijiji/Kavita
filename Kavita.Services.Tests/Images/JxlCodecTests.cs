using System.IO;
using Kavita.Services.Images;

namespace Kavita.Services.Tests.Images;

public class JxlCodecTests
{
    // The two forms a JPEG XL file can take: a bare codestream, or the ISO box container
    private static readonly byte[] Codestream = [0xFF, 0x0A, 0x00, 0x00, 0x00, 0x00];
    private static readonly byte[] Container =
        [0x00, 0x00, 0x00, 0x0C, 0x4A, 0x58, 0x4C, 0x20, 0x0D, 0x0A, 0x87, 0x0A, 0x00, 0x00];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46];
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [Fact]
    public void IsJxlHeader_DetectsCodestream()
    {
        Assert.True(JxlCodec.IsJxlHeader(Codestream));
    }

    [Fact]
    public void IsJxlHeader_DetectsContainer()
    {
        Assert.True(JxlCodec.IsJxlHeader(Container));
    }

    public static TheoryData<byte[]> NotJxl()
    {
        var data = new TheoryData<byte[]>
        {
            Jpeg,
            Png,
            new byte[] {0xFF},
            Array.Empty<byte>(),
            // The container signature with a wrong byte in the box type
            new byte[] {0x00, 0x00, 0x00, 0x0C, 0x4A, 0x58, 0x4C, 0x21, 0x0D, 0x0A, 0x87, 0x0A}
        };
        return data;
    }

    [Theory]
    [MemberData(nameof(NotJxl))]
    public void IsJxlHeader_RejectsOtherFormats(byte[] header)
    {
        Assert.False(JxlCodec.IsJxlHeader(header));
    }

    [Fact]
    public void IsJxlBuffer_UsesTheSameSignature()
    {
        Assert.True(JxlCodec.IsJxlBuffer(Container));
        Assert.False(JxlCodec.IsJxlBuffer(Jpeg));
        Assert.False(JxlCodec.IsJxlBuffer([]));
    }

    [Fact]
    public void IsJxlFile_ReadsTheHeaderNotTheName()
    {
        var jxl = Path.Join(Path.GetTempPath(), $"{Guid.NewGuid():N}.bin");
        var jpeg = Path.Join(Path.GetTempPath(), $"{Guid.NewGuid():N}.jxl");
        try
        {
            File.WriteAllBytes(jxl, Container);
            File.WriteAllBytes(jpeg, Jpeg);

            Assert.True(JxlCodec.IsJxlFile(jxl));
            // A JPEG renamed to .jxl must not be treated as JXL
            Assert.False(JxlCodec.IsJxlFile(jpeg));
            Assert.False(JxlCodec.IsJxlFile(Path.Join(Path.GetTempPath(), $"{Guid.NewGuid():N}.jxl")));
        }
        finally
        {
            File.Delete(jxl);
            File.Delete(jpeg);
        }
    }

    [Fact]
    public void LooksLikeJxl_RewindsASeekableStream()
    {
        using var stream = new MemoryStream(Container);
        Assert.True(JxlCodec.LooksLikeJxl(stream));
        Assert.Equal(0, stream.Position);
    }

    [Fact]
    public void LooksLikeJxl_CannotRewindANonSeekableStream()
    {
        using var inner = new MemoryStream(Jpeg);
        using var stream = new NonSeekableStream(inner);

        Assert.False(JxlCodec.LooksLikeJxl(stream));
        // Nothing can be rewound, which is why ImagePipeline buffers a non-seekable source before sniffing it
        Assert.Equal(Jpeg.Length, inner.Position);
    }

    private sealed class NonSeekableStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void Extension_MatchesWhatTheParserAccepts()
    {
        Assert.Equal(".jxl", JxlCodec.Extension);
        Assert.Matches(Scanner.Parser.ImageFileExtensions, "page" + JxlCodec.Extension);
    }
}
