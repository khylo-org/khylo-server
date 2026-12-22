using System;
using System.Collections.Generic;

namespace Khylo.Api.Models.HomeProfileDtos;

/// <summary>
/// What a kids profile is limited to.
/// </summary>
public class KidsLimitsDto
{
    /// <summary>
    /// Gets or sets the highest rating score the profile may watch.
    /// </summary>
    public int? MaxParentalRating { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the profile may watch unrated (NR) titles.
    /// </summary>
    public bool AllowUnrated { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the profile may watch Live TV.
    /// </summary>
    public bool AllowLiveTv { get; set; }

    /// <summary>
    /// Gets or sets the libraries the profile can see.
    /// </summary>
    public IReadOnlyList<Guid> Libraries { get; set; } = [];
}
