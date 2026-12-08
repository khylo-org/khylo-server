namespace Khylo.Controller.Dvd;

/// <summary>An audio track on the disc.</summary>
public sealed class DvdAudioTrack
{
    /// <summary>Gets the position among the title's audio tracks, from 0.</summary>
    public int Index { get; init; }

    /// <summary>Gets the ffmpeg codec name.</summary>
    public string Codec { get; init; } = "ac3";

    /// <summary>Gets the channel count.</summary>
    public int Channels { get; init; }

    /// <summary>Gets the three-letter language code, or null.</summary>
    public string? Language { get; init; }

    /// <summary>Gets the language's name, or null.</summary>
    public string? LanguageName { get; init; }

    /// <summary>Gets a note such as "Director's commentary", or null.</summary>
    public string? Note { get; init; }

    /// <summary>Gets which of the disc's audio streams holds the track (null when it's the one in its own place).</summary>
    internal int? Stream { get; init; }

    /// <summary>Gets the number ffmpeg knows the track by.</summary>
    internal int StreamId => FirstId + (Stream ?? Index);

    private int FirstId => Codec switch { "mp2" => 0x1C0, "dts" => 0x88, "pcm_dvd" => 0xA0, _ => 0x80 };

    /// <summary>The same track, held in a given stream.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The track.</returns>
    internal DvdAudioTrack At(int stream)
        => new() { Index = Index, Codec = Codec, Channels = Channels, Language = Language, LanguageName = LanguageName, Note = Note, Stream = stream };
}
