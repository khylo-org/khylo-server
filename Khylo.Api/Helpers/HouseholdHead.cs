using Khylo.Database.Implementations.Entities;

namespace Khylo.Api.Helpers;

/// <summary>
/// The head of a household: the person whose home it is (not a profile in someone else's home, not a kids profile, and not
/// an administrator account that only manages the server). Only they sign a device out of the account, change server or
/// update an app. Grown-ups in the home may still let their own devices in; kids may not. Someone the server is shared with
/// outside the home is the head of their own.
/// </summary>
public static class HouseholdHead
{
    /// <summary>The message the apps show when a kids profile tries to let a device in.</summary>
    public const string NotOnKids = "Kids profiles can't add devices or approve codes. Ask a grown-up.";

    /// <summary>
    /// Says whether a user is the head of their household.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="store">The households.</param>
    /// <returns>True for the person whose home it is.</returns>
    public static bool Is(User? user, HomeProfileStore store)
        => user is not null
            && !AdminOnlyAccount.Is(user)
            && store.GetOwner(user.Id).Equals(user.Id)
            && !store.IsKids(user.Id);

    /// <summary>
    /// Says whether a user may let devices in (approve a code, sign in another device): anyone but a kids profile.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="store">The households.</param>
    /// <returns>False for a kids profile.</returns>
    public static bool MayAddDevices(User? user, HomeProfileStore store)
        => user is not null && !store.IsKids(user.Id);
}
