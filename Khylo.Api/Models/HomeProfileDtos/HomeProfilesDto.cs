using System;
using System.Collections.Generic;

namespace Khylo.Api.Models.HomeProfileDtos;

/// <summary>
/// A household's profiles.
/// </summary>
public class HomeProfilesDto
{
    /// <summary>
    /// Gets or sets the profiles, the owner first.
    /// </summary>
    public IReadOnlyList<HomeProfileDto> Profiles { get; set; } = Array.Empty<HomeProfileDto>();

    /// <summary>
    /// Gets or sets a value indicating whether the caller can add and remove profiles.
    /// </summary>
    public bool CanManage { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the caller may sign a device out of the account, change server and update the
    /// app: true for the head of the household and for every administrator account, false for kids and the other profiles in
    /// the home.
    /// </summary>
    public bool IsHeadOfHousehold { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the caller may let devices in (approve a code, sign in another device).
    /// False only for kids profiles.
    /// </summary>
    public bool CanAddDevices { get; set; }
}
