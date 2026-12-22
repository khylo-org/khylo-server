using System;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Khylo.Api.Extensions;
using Khylo.Api.Helpers;
using Khylo.Api.Models.HomeProfileDtos;
using Khylo.Common.Api;
using Khylo.Common.Configuration;
using Khylo.Common.Extensions;
using Khylo.Controller.Authentication;
using Khylo.Controller.Library;
using Khylo.Data;
using Khylo.Database.Implementations.Entities;
using Khylo.Database.Implementations.Enums;
using Khylo.Extensions;
using Khylo.Model.Activity;
using Khylo.Model.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Khylo.Api.Controllers;

/// <summary>
/// Home profiles in the dashboard: whether users the server is shared with may add profiles for
/// their own household, how many, and every household on the server. Also keeping the server's
/// administrator account apart from the account used for watching.
/// </summary>
[Route("Khylo/HomeProfiles/Admin")]
[Authorize(Policy = Policies.RequiresElevation)]
public class HomeProfilesAdminController : BaseKhyloApiController
{
    private readonly IUserManager _userManager;
    private readonly IActivityManager _activityManager;
    private readonly HomeProfileStore _store;

    /// <summary>
    /// Initializes a new instance of the <see cref="HomeProfilesAdminController"/> class.
    /// </summary>
    /// <param name="userManager">The user manager.</param>
    /// <param name="applicationPaths">The application paths.</param>
    /// <param name="activityManager">The activity log.</param>
    public HomeProfilesAdminController(IUserManager userManager, IApplicationPaths applicationPaths, IActivityManager activityManager)
    {
        _userManager = userManager;
        _activityManager = activityManager;
        _store = new HomeProfileStore(applicationPaths.ConfigurationDirectoryPath);
    }

    /// <summary>
    /// Gets the home profile settings and every household.
    /// </summary>
    /// <response code="200">The settings and households.</response>
    /// <returns>The settings, and each user who owns (or could own) a home.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<HomeProfilesAdminDto> Get()
    {
        var (allowByDefault, maxProfiles) = _store.GetSettings();
        var households = _store.GetHouseholds();
        var profileIds = households.Values.SelectMany(p => p).ToHashSet();

        var users = _userManager.GetUsers()
            .Where(u => !profileIds.Contains(u.Id))
            .OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase)
            .Select(u =>
            {
                var isAdmin = u.HasPermission(PermissionKind.IsAdministrator);
                var managesOnly = AdminOnlyAccount.Is(u);
                var members = households.TryGetValue(u.Id, out var list) ? list : [];
                return new HomeProfilesAdminUserDto
                {
                    Id = u.Id,
                    Name = u.Username,
                    IsAdministrator = isAdmin,
                    ManagesServerOnly = managesOnly,
                    Allowed = _store.GetUserAllowance(u.Id),
                    CanAddProfiles = !managesOnly && (isAdmin || _store.MayAddProfiles(u.Id)),
                    Profiles = members
                        .Select(id => _userManager.GetUserById(id))
                        .Where(p => p is not null)
                        .Select(p => new HomeProfileDto { Id = p!.Id, Name = p.Username, IsKids = _store.IsKids(p.Id), HasPin = _store.HasPin(p.Id) })
                        .ToList(),
                };
            })
            .ToList();

        return new HomeProfilesAdminDto { AllowByDefault = allowByDefault, MaxProfilesPerHome = maxProfiles, Users = users };
    }

    /// <summary>
    /// Saves the server-wide home profile settings.
    /// </summary>
    /// <param name="request">The settings.</param>
    /// <response code="204">Saved.</response>
    /// <returns>No content.</returns>
    [HttpPost("Settings")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult SaveSettings([FromBody, Required] HomeProfilesSettingsRequest request)
    {
        _store.SetSettings(request.AllowByDefault, request.MaxProfilesPerHome);
        return NoContent();
    }

    /// <summary>
    /// Keeps the caller's administrator account for managing the server only, and makes the account to watch with.
    /// Used by setup: any profiles already added move to the new account.
    /// </summary>
    /// <param name="request">The watching account's name and password.</param>
    /// <response code="200">The watching account was made.</response>
    /// <response code="400">The name or password won't do, or the caller's account already only manages the server.</response>
    /// <returns>The new account.</returns>
    [HttpPost("WatchAccount")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<HomeProfileDto>> CreateWatchAccount([FromBody, Required] NewAccountRequest request)
    {
        var admin = CallerAdministrator();
        if (admin is null)
        {
            return BadRequest("Sign in as an administrator.");
        }

        if (AdminOnlyAccount.Is(admin))
        {
            return BadRequest("This account already only manages the server.");
        }

        var name = request.Name?.Trim();
        if (NewAccountProblem(name, request.Password) is { } problem)
        {
            return BadRequest(problem);
        }

        var (watch, error) = await CreateAccountAsync(name!, request.Password!, policy => policy.EnableLiveTvManagement = true).ConfigureAwait(false);
        if (watch is null)
        {
            return BadRequest(error);
        }

        // No one at home may switch into the administrator, so its home and its place in any other go to the new account
        _store.MoveProfiles(admin.Id, watch.Id);
        _store.RemoveProfile(admin.Id);
        _store.SetUserAllowance(watch.Id, true);

        var adminPolicy = _userManager.GetUserDto(admin).Policy;
        adminPolicy.IsHidden = true;
        adminPolicy.EnableMediaPlayback = false;
        await _userManager.UpdatePolicyAsync(admin.Id, adminPolicy).ConfigureAwait(false);

        await LogAsync($"{admin.Username} now only manages the server; {watch.Username} was made for watching", admin.Id).ConfigureAwait(false);
        return new HomeProfileDto { Id = watch.Id, Name = watch.Username, IsOwner = true };
    }

    /// <summary>
    /// For a server that is already set up: makes a new administrator account that only manages the server, and turns the
    /// caller's account into an ordinary one. The caller keeps its watch history, home profiles and signed-in devices.
    /// </summary>
    /// <param name="request">The new administrator's name and password, and the caller's current password.</param>
    /// <response code="200">The new administrator account was made.</response>
    /// <response code="400">The name or password won't do, or the caller's account already only manages the server.</response>
    /// <response code="403">The current password is wrong.</response>
    /// <response code="429">Too many wrong passwords.</response>
    /// <returns>The new administrator account.</returns>
    [HttpPost("SeparateAdmin")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<HomeProfileDto>> SeparateAdmin([FromBody, Required] NewAccountRequest request)
    {
        var caller = CallerAdministrator();
        if (caller is null)
        {
            return BadRequest("Sign in as an administrator.");
        }

        if (AdminOnlyAccount.Is(caller))
        {
            return BadRequest("This account already only manages the server.");
        }

        var name = request.Name?.Trim();
        if (NewAccountProblem(name, request.Password) is { } problem)
        {
            return BadRequest(problem);
        }

        // This hands the server to a different account, so a browser left signed in isn't enough: the password again,
        // with wrong ones pausing further tries just like signing in
        var passwordKey = "password:" + caller.Id.ToString("N", CultureInfo.InvariantCulture);
        var remote = HttpContext.GetNormalizedRemoteIP().ToString();
        if (LoginThrottle.RetryAfter(passwordKey, remote) is { } wait)
        {
            Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return StatusCode(StatusCodes.Status429TooManyRequests, "Too many wrong passwords. Try again in a few minutes.");
        }

        var signedIn = await _userManager.AuthenticateUser(caller.Username, request.CurrentPassword ?? string.Empty, remote, false).ConfigureAwait(false);
        if (signedIn is null)
        {
            LoginThrottle.RecordFailure(passwordKey, remote);
            return StatusCode(StatusCodes.Status403Forbidden, "That isn't your current password.");
        }

        LoginThrottle.RecordSuccess(passwordKey, remote);

        var (admin, error) = await CreateAccountAsync(
            name!,
            request.Password!,
            policy =>
            {
                policy.IsAdministrator = true;
                policy.IsHidden = true;
                policy.EnableMediaPlayback = false;
                policy.EnableContentDeletion = true;
                policy.EnableRemoteControlOfOtherUsers = true;
            }).ConfigureAwait(false);
        if (admin is null)
        {
            return BadRequest(error);
        }

        // The new administrator exists, so the caller can stop being one. Nothing else about the account changes, apart
        // from the rights that would let a signed-in TV remove files or control other people's screens
        try
        {
            var current = _userManager.GetUserById(caller.Id)!;
            var policy = _userManager.GetUserDto(current).Policy;
            policy.IsAdministrator = false;
            policy.EnableContentDeletion = false;
            policy.EnableContentDeletionFromFolders = [];
            policy.EnableRemoteControlOfOtherUsers = false;
            policy.EnableLiveTvManagement = true;
            await _userManager.UpdatePolicyAsync(caller.Id, policy).ConfigureAwait(false);
        }
        catch
        {
            await _userManager.DeleteUserAsync(admin.Id).ConfigureAwait(false);
            throw;
        }

        _store.SetUserAllowance(caller.Id, true);
        await LogAsync($"The server is now managed by {admin.Username}; {caller.Username} is an ordinary account", caller.Id).ConfigureAwait(false);
        return new HomeProfileDto { Id = admin.Id, Name = admin.Username };
    }

    /// <summary>
    /// Sets whether one user may add home profiles.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="request">True, false, or null to follow the server default.</param>
    /// <response code="204">Saved.</response>
    /// <response code="404">No such user.</response>
    /// <returns>No content.</returns>
    [HttpPost("Users/{userId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult SetUserAllowance([FromRoute, Required] Guid userId, [FromBody, Required] HomeProfilesUserAllowanceRequest request)
    {
        if (_userManager.GetUserById(userId) is null)
        {
            return NotFound();
        }

        _store.SetUserAllowance(userId, request.Allowed);
        return NoContent();
    }

    /// <summary>
    /// Removes a profile from any home, along with its watch history.
    /// </summary>
    /// <param name="profileId">The profile.</param>
    /// <response code="204">Removed.</response>
    /// <response code="404">Not a home profile.</response>
    /// <returns>No content.</returns>
    [HttpDelete("Profiles/{profileId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> DeleteProfile([FromRoute, Required] Guid profileId)
    {
        // Only profiles (members of someone's home) can be removed here, never a home's owner
        if (_store.GetOwner(profileId).Equals(profileId) || _userManager.GetUserById(profileId) is null)
        {
            return NotFound();
        }

        await _userManager.DeleteUserAsync(profileId).ConfigureAwait(false);
        _store.RemoveProfile(profileId);
        return NoContent();
    }

    // The signed-in administrator; null for an API key, which isn't a person's account
    private User? CallerAdministrator()
    {
        var callerId = User.GetUserId();
        var caller = callerId.IsEmpty() ? null : _userManager.GetUserById(callerId);
        return caller is not null && caller.HasPermission(PermissionKind.IsAdministrator) ? caller : null;
    }

    private string? NewAccountProblem(string? name, string? password)
    {
        if (string.IsNullOrEmpty(name))
        {
            return "Enter a name for the new account.";
        }

        if (_userManager.GetUserByName(name) is not null)
        {
            return "Someone on this server already has that name.";
        }

        return PasswordPolicy.Problem(password, name);
    }

    // A new account with its password and access in place; if any part fails, nothing is left behind
    private async Task<(User? Account, string? Error)> CreateAccountAsync(string name, string password, Action<UserPolicy> access)
    {
        User created;
        try
        {
            created = await _userManager.CreateUserAsync(name).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            return (null, "That name can't be used. Try letters and numbers.");
        }

        try
        {
            await _userManager.ChangePassword(created.Id, password).ConfigureAwait(false);
            var policy = _userManager.GetUserDto(_userManager.GetUserById(created.Id)!).Policy;
            access(policy);
            await _userManager.UpdatePolicyAsync(created.Id, policy).ConfigureAwait(false);
        }
        catch
        {
            await _userManager.DeleteUserAsync(created.Id).ConfigureAwait(false);
            throw;
        }

        return (_userManager.GetUserById(created.Id), null);
    }

    private Task LogAsync(string what, Guid userId)
        => _activityManager.CreateAsync(new ActivityLog(what, "HomeProfiles", userId)
        {
            ShortOverview = "IP address: " + HttpContext.GetNormalizedRemoteIP()
        });
}
