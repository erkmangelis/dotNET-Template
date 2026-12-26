namespace Acme.Notes.Api.UnitTests.Features.Media;

public sealed class MediaSignaturesTests
{
    [Theory]
    [InlineData(new byte[] { 0, 0, 0, 0x20, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6F, 0x6D }, "clip", FileSignatures.Mp4)]
    [InlineData(new byte[] { 0, 0, 0, 0x20, 0x66, 0x74, 0x79, 0x70, 0x4D, 0x34, 0x41, 0x20 }, "song", FileSignatures.M4a)]
    [InlineData(new byte[] { 0, 0, 0, 0x14, 0x66, 0x74, 0x79, 0x70, 0x71, 0x74, 0x20, 0x20 }, "clip", FileSignatures.QuickTime)]
    [InlineData(new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 0x01 }, "clip.webm", FileSignatures.Webm)]
    [InlineData(new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 0x01 }, "clip.mkv", FileSignatures.Matroska)]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 1, 2, 3, 4, 0x57, 0x41, 0x56, 0x45 }, "x", FileSignatures.Wav)]
    [InlineData(new byte[] { 0x4F, 0x67, 0x67, 0x53, 0 }, "x", FileSignatures.Ogg)]
    [InlineData(new byte[] { 0x66, 0x4C, 0x61, 0x43, 0 }, "x", FileSignatures.Flac)]
    [InlineData(new byte[] { 0x49, 0x44, 0x33, 4 }, "x", FileSignatures.Mp3)]
    [InlineData(new byte[] { 0xFF, 0xFB, 0x90 }, "x", FileSignatures.Mp3)]
    [InlineData(new byte[] { 0xFF, 0xF1, 0x50 }, "x", FileSignatures.Aac)]
    public void Video_and_audio_types_are_told_by_their_signature(byte[] header, string fileName, string expected)
    {
        Assert.Equal(expected, FileSignatures.Detect(header, fileName));
        Assert.True(FileSignatures.IsMedia(expected));
    }

    [Fact]
    public void A_jpeg_is_still_a_jpeg()
    {
        Assert.Equal(FileSignatures.Jpeg, FileSignatures.Detect([0xFF, 0xD8, 0xFF, 0xE0], "x"));
        Assert.False(FileSignatures.IsMedia(FileSignatures.Jpeg));
    }
}
