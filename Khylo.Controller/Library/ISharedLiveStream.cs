using System;

namespace Khylo.Controller.Library;

/// <summary>A live channel that is fetched once and passed on to everyone watching it.</summary>
public interface ISharedLiveStream : ILiveStream
{
    /// <summary>Raised when the channel is no longer being fetched.</summary>
    event EventHandler? Ended;

    /// <summary>Gets how many viewers and recordings are reading the channel right now.</summary>
    int Readers { get; }

    /// <summary>Gets a value indicating whether the channel is being fetched, and so uses one of the provider's connections.</summary>
    bool IsRunning { get; }

    /// <summary>
    /// Says that a viewer left and, by the count, nobody is left. The channel stops as soon as nothing reads it, and goes on
    /// when somebody still does: apps sometimes say goodbye twice, and that mustn't cut off the others.
    /// </summary>
    void CloseWhenUnused();
}
