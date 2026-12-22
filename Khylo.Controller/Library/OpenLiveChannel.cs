using System;

namespace Khylo.Controller.Library;

/// <summary>A live channel that is on somewhere in the house.</summary>
/// <param name="ItemId">The channel.</param>
/// <param name="Viewers">How many viewers and recordings it has.</param>
public sealed record OpenLiveChannel(Guid ItemId, int Viewers);
