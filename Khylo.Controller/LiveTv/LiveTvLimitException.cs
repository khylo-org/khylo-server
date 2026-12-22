namespace Khylo.Controller.LiveTv;

/// <summary>All the connections the provider allows are in use for other channels.</summary>
public class LiveTvLimitException : LiveTvConflictException
{
    /// <summary>Initializes a new instance of the <see cref="LiveTvLimitException"/> class.</summary>
    /// <param name="message">The message.</param>
    public LiveTvLimitException(string message)
        : base(message)
    {
    }
}
