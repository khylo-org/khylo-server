using Khylo.Data;
using Khylo.Database.Implementations.Entities;
using Khylo.Database.Implementations.Enums;

namespace Khylo.Api.Helpers;

/// <summary>
/// An administrator account kept only for managing the server: media playback is switched off for it (apps honour that;
/// the streaming routes don't check it), and it is never one of the profiles people at home switch between.
/// </summary>
public static class AdminOnlyAccount
{
    /// <summary>
    /// Says whether a user is an administrator account that only manages the server.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <returns>True for an administrator with media playback switched off.</returns>
    public static bool Is(User? user)
        => user is not null && user.HasPermission(PermissionKind.IsAdministrator) && !user.HasPermission(PermissionKind.EnableMediaPlayback);
}
