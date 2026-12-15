using TagLib;

namespace YtMp3.Core;

/// <summary>Writes title / artist / year / source URL / cover art using TagLibSharp (MP3: ID3v2.3, Ogg: Vorbis comments, M4A: iTunes atoms).</summary>
public static class AudioTagger
{
    static AudioTagger()
    {
        // ID3v2.3 is what Windows Explorer and most car stereos read reliably.
        TagLib.Id3v2.Tag.DefaultVersion = 3;
        TagLib.Id3v2.Tag.ForceDefaultVersion = true;
    }

    public static void Apply(string filePath, VideoMetadata video, CoverArt? cover)
    {
        using var file = TagLib.File.Create(filePath);
        var tag = file.Tag;

        tag.Title = video.Title;
        tag.Performers = [video.Author];
        tag.Comment = video.Url;
        if (video.UploadDate is { } date)
            tag.Year = (uint)date.Year;

        if (cover is not null)
        {
            tag.Pictures =
            [
                new Picture(new ByteVector(cover.Data))
                {
                    Type = PictureType.FrontCover,
                    MimeType = cover.MimeType,
                    Description = "Cover",
                },
            ];
        }

        file.Save();
    }

    internal static string? DetectImageMimeType(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return "image/jpeg";
        if (data.Length >= 8 && data[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            return "image/png";
        return null;
    }
}
