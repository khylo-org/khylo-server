using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using Khylo.Api.Constants;
using Khylo.Api.Extensions;
using Khylo.Api.Helpers;
using Khylo.Common.Api;
using Khylo.Common.Configuration;
using Khylo.Common.Extensions;
using Khylo.Common.Net;
using Khylo.Controller.Authentication;
using Khylo.Controller.Library;
using Khylo.Controller.Net;
using Khylo.Controller.QuickConnect;
using Khylo.Data;
using Khylo.Database.Implementations.Entities;
using Khylo.Database.Implementations.Enums;
using Khylo.Model.Activity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Khylo.Api.Controllers;

/// <summary>
/// "Forgot password" by approval (Docs/SIGN_IN.md, Forgot password): the sign-in page asks for a reset and shows a code; the
/// person types it on a device still signed in as them, or tells an administrator who types it in the dashboard; the sign-in
/// page then sets a new password. The file PIN on the server (<c>Users/ForgotPassword</c>) stays as the last resort.
/// </summary>
[Route("Khylo/PasswordReset")]
[Tags("Authentication")]
public class KhyloPasswordResetController : BaseKhyloApiController
{
    private readonly IPasswordResetRequests _requests;
    private readonly IUserManager _userManager;
    private readonly INetworkManager _networkManager;
    private readonly IAuthorizationContext _authContext;
    private readonly IActivityManager _activityManager;
    private readonly IQuickConnect _quickConnect;
    private readonly HomeProfileStore _households;

    /// <summary>
    /// Initializes a new instance of the <see cref="KhyloPasswordResetController"/> class.
    /// </summary>
    /// <param name="requests">The waiting requests.</param>
    /// <param name="userManager">The user manager.</param>
    /// <param name="networkManager">The network manager.</param>
    /// <param name="authContext">The authorization context.</param>
    /// <param name="activityManager">The activity log.</param>
    /// <param name="quickConnect">Quick Connect (a code typed here may be one of its codes instead).</param>
    /// <param name="applicationPaths">The application paths, for the households.</param>
    public KhyloPasswordResetController(
        IPasswordResetRequests requests,
        IUserManager userManager,
        INetworkManager networkManager,
        IAuthorizationContext authContext,
        IActivityManager activityManager,
        IQuickConnect quickConnect,
        IApplicationPaths applicationPaths)
    {
        _requests = requests;
        _userManager = userManager;
        _networkManager = networkManager;
        _authContext = authContext;
        _activityManager = activityManager;
        _quickConnect = quickConnect;
        _households = new HomeProfileStore(applicationPaths.ConfigurationDirectoryPath);
    }

    /// <summary>
    /// Asks for a password reset. The answer looks the same whether or not the name exists.
    /// </summary>
    /// <param name="request">The user name.</param>
    /// <response code="200">The code to read out, and the secret to follow the request with.</response>
    /// <response code="429">Too many requests from this address.</response>
    /// <returns>The code.</returns>
    [HttpPost]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<PasswordResetStartResult>> Start([FromBody, Required] PasswordResetStartRequest request)
    {
        var remote = HttpContext.GetNormalizedRemoteIP().ToString();
        var name = (request.UserName ?? string.Empty).Trim();
        var user = string.IsNullOrEmpty(name) ? null : _userManager.GetUserByName(name);

        // Only an account that could sign in from here can be reset from here; any other gets a code that is never approved
        var approvable = user is not null
            && !user.HasPermission(PermissionKind.IsDisabled)
            && (FromHome() || user.HasPermission(PermissionKind.EnableRemoteAccess));

        var auth = await _authContext.GetAuthorizationInfo(Request).ConfigureAwait(false);
        var device = auth.Device ?? auth.Client ?? "a web browser";
        var started = _requests.Start(approvable ? user!.Id : null, approvable ? user!.Username : name, device, remote);
        if (started is null)
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, "Too many requests. Try again in a few minutes.");
        }

        return new PasswordResetStartResult
        {
            Code = started.Code,
            Secret = started.Secret,
            ExpiresAt = started.ExpiresAt,
            ExpiresInSeconds = (int)Math.Round((started.ExpiresAt - DateTime.UtcNow).TotalSeconds)
        };
    }

    /// <summary>
    /// Where a request stands, for the sign-in page waiting on it.
    /// </summary>
    /// <param name="secret">The request's secret.</param>
    /// <response code="200">Waiting, Approved or Gone.</response>
    /// <returns>The stage.</returns>
    [HttpGet("{secret}")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PasswordResetStatus> Status([FromRoute, Required] string secret)
        => new PasswordResetStatus { Stage = _requests.StageOf(secret).ToString() };

    /// <summary>
    /// Approves a request by the code the person read out: one's own, or anyone's for an administrator.
    /// </summary>
    /// <param name="request">The code.</param>
    /// <response code="200">Approved; the name of the account it was for.</response>
    /// <response code="403">The caller is a kids profile.</response>
    /// <response code="404">No open request this person may approve has that code.</response>
    /// <response code="409">It was already approved.</response>
    /// <response code="429">Too many wrong codes.</response>
    /// <returns>Whose password may now be reset.</returns>
    [HttpPost("Approve")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<PasswordResetApproved>> Approve([FromBody, Required] PasswordResetApproveRequest request)
    {
        var approver = _userManager.GetUserById(User.GetUserId());
        if (approver is null)
        {
            return Unauthorized();
        }

        // Kids profiles don't approve codes (an administrator always may)
        if (!HouseholdHead.MayAddDevices(approver, _households) && !User.IsInRole(UserRoles.Administrator))
        {
            return StatusCode(StatusCodes.Status403Forbidden, HouseholdHead.NotOnKids);
        }

        // A Quick Connect code typed in the same box (the web app's Add a device page tries a reset first) isn't a wrong guess
        if (_quickConnect.IsCodeInUse(request.Code ?? string.Empty))
        {
            return NotFound("No password reset is waiting with that code.");
        }

        var auth = await _authContext.GetAuthorizationInfo(Request).ConfigureAwait(false);
        var outcome = await PasswordResetApprover.ApproveAsync(
            _requests,
            _activityManager,
            request.Code ?? string.Empty,
            approver,
            User.IsInRole(UserRoles.Administrator),
            HttpContext.GetNormalizedRemoteIP().ToString(),
            auth.Device ?? auth.Client ?? "a signed-in device").ConfigureAwait(false);
        return outcome switch
        {
            { Outcome: PasswordResetApprovalOutcome.Approved } => new PasswordResetApproved { UserName = outcome.Request!.UserName },
            { Outcome: PasswordResetApprovalOutcome.AlreadyApproved } => StatusCode(StatusCodes.Status409Conflict, "That reset was already approved."),
            null => StatusCode(StatusCodes.Status429TooManyRequests, "Too many wrong codes. Try again in a few minutes."),
            _ => NotFound("No password reset is waiting with that code.")
        };
    }

    /// <summary>
    /// Sets the new password for an approved request. Used once.
    /// </summary>
    /// <param name="secret">The request's secret.</param>
    /// <param name="request">The new password.</param>
    /// <response code="200">The password was changed; the account's name, to sign in with.</response>
    /// <response code="400">The password doesn't meet the rules.</response>
    /// <response code="404">The request isn't approved, ran out, or was used.</response>
    /// <returns>The account's name.</returns>
    [HttpPost("{secret}/Complete")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PasswordResetApproved>> Complete([FromRoute, Required] string secret, [FromBody, Required] PasswordResetCompleteRequest request)
    {
        var approved = _requests.Approved(secret);
        var user = approved is null ? null : _userManager.GetUserById(approved.UserId);
        if (approved is null || user is null || user.HasPermission(PermissionKind.IsDisabled)
            || !(FromHome() || user.HasPermission(PermissionKind.EnableRemoteAccess)))
        {
            return NotFound("This reset isn't approved, or it has run out. Start again.");
        }

        if (PasswordPolicy.Problem(request.NewPassword, user.Username) is { } problem)
        {
            return BadRequest(problem);
        }

        // Used up before anything changes, so two pages racing get one success
        if (_requests.Take(secret) is null)
        {
            return NotFound("This reset isn't approved, or it has run out. Start again.");
        }

        await _userManager.ChangePassword(user.Id, request.NewPassword!).ConfigureAwait(false);
        await _activityManager.CreateAsync(new ActivityLog(
            $"{user.Username}'s password was reset (approved by {approved.ApprovedBy})",
            "PasswordReset",
            user.Id)
        {
            ShortOverview = $"Requested from {approved.FromDevice}, IP address {approved.FromAddress}; set from IP address {HttpContext.GetNormalizedRemoteIP()}"
        }).ConfigureAwait(false);

        return new PasswordResetApproved { UserName = user.Username };
    }

    /// <summary>
    /// The requests waiting for approval (never their codes), for administrators.
    /// </summary>
    /// <response code="200">The waiting requests.</response>
    /// <returns>The requests.</returns>
    [HttpGet("Requests")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IEnumerable<PasswordResetWaiting>> Requests()
        => _requests.Waiting().Select(r => new PasswordResetWaiting
        {
            Id = r.Id,
            UserName = r.UserName,
            RequestedAt = r.RequestedAt,
            FromDevice = r.FromDevice,
            FromAddress = r.FromAddress
        }).ToList();

    /// <summary>
    /// Turns a request down.
    /// </summary>
    /// <param name="id">The request's id.</param>
    /// <response code="204">Turned down.</response>
    /// <response code="404">No such request.</response>
    /// <returns>Nothing.</returns>
    [HttpDelete("Requests/{id}")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Deny([FromRoute, Required] Guid id)
        => _requests.Deny(id) ? NoContent() : NotFound();

    private bool FromHome() => HttpContext.IsLocal() || _networkManager.IsInLocalNetwork(HttpContext.GetNormalizedRemoteIP());

    /// <summary>Asks for a reset.</summary>
    public class PasswordResetStartRequest
    {
        /// <summary>Gets or sets the user name.</summary>
        public string? UserName { get; set; }
    }

    /// <summary>A new request.</summary>
    public class PasswordResetStartResult
    {
        /// <summary>Gets or sets the code to read out to the approver.</summary>
        public string Code { get; set; } = string.Empty;

        /// <summary>Gets or sets the secret the sign-in page follows the request with.</summary>
        public string Secret { get; set; } = string.Empty;

        /// <summary>Gets or sets when the code runs out.</summary>
        public DateTime ExpiresAt { get; set; }

        /// <summary>Gets or sets how many seconds the code lasts.</summary>
        public int ExpiresInSeconds { get; set; }
    }

    /// <summary>Where a request stands.</summary>
    public class PasswordResetStatus
    {
        /// <summary>Gets or sets the stage: Waiting, Approved or Gone.</summary>
        public string Stage { get; set; } = string.Empty;
    }

    /// <summary>A code to approve.</summary>
    public class PasswordResetApproveRequest
    {
        /// <summary>Gets or sets the code.</summary>
        public string? Code { get; set; }
    }

    /// <summary>The account a reset is for.</summary>
    public class PasswordResetApproved
    {
        /// <summary>Gets or sets the account's name.</summary>
        public string UserName { get; set; } = string.Empty;
    }

    /// <summary>The new password.</summary>
    public class PasswordResetCompleteRequest
    {
        /// <summary>Gets or sets the new password.</summary>
        public string? NewPassword { get; set; }
    }

    /// <summary>A request waiting for approval, as administrators see it (no code).</summary>
    public class PasswordResetWaiting
    {
        /// <summary>Gets or sets its id.</summary>
        public Guid Id { get; set; }

        /// <summary>Gets or sets the account's name.</summary>
        public string UserName { get; set; } = string.Empty;

        /// <summary>Gets or sets when it was asked for.</summary>
        public DateTime RequestedAt { get; set; }

        /// <summary>Gets or sets the device it came from.</summary>
        public string FromDevice { get; set; } = string.Empty;

        /// <summary>Gets or sets the address it came from.</summary>
        public string FromAddress { get; set; } = string.Empty;
    }
}
