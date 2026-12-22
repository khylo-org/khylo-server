namespace Khylo.Controller.Dvd;

/// <summary>A subtitle track on the disc.</summary>
public sealed class DvdSubtitleTrack
{
    /// <summary>Gets the position among the title's subtitle tracks, from 0.</summary>
    public int Index { get; init; }

    /// <summary>Gets the three-letter language code, or null.</summary>
    public string? Language { get; init; }

    /// <summary>Gets the language's name, or null.</summary>
    public string? LanguageName { get; init; }

    /// <summary>Gets a note such as "Forced" or "Director's commentary", or null.</summary>
    public string? Note { get; init; }

    /// <summary>Gets which of the disc's subtitle streams holds the track (null when it's the one in its own place).</summary>
    internal int? Stream { get; init; }

    /// <summary>Gets the number ffmpeg knows the track by.</summary>
    internal int StreamId => 0x20 + (Stream ?? Index);

    /// <summary>The same track, held in a given stream.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The track.</returns>
    internal DvdSubtitleTrack At(int stream)
        => new() { Index = Index, Language = Language, LanguageName = LanguageName, Note = Note, Stream = stream };
}
