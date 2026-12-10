using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Khylo.Api.Extensions;
using Khylo.Api.Helpers;
using Khylo.Common.Configuration;
using Khylo.Common.Extensions;
using Khylo.Controller.Authentication;
using Khylo.Controller.Library;
using Khylo.Controller.Net;
using Khylo.Controller.QuickConnect;
using Khylo.Data;
using Khylo.Model.Activity;
using Khylo.Model.QuickConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Khylo.Api.Controllers;

/// <summary>
/// Quick connect controller.
/// </summary>
[Tags("Authentication")]
public class QuickConnectController : BaseKhyloApiController
{
    private readonly IQuickConnect _quickConnect;
    private readonly IAuthorizationContext _authContext;
    private readonly IPasswordResetRequests _resetRequests;
    private readonly IUserManager _userManager;
    private readonly IActivityManager _activityManager;
    private readonly HomeProfileStore _households;

    /// <summary>
    /// Initializes a new instance of the <see cref="QuickConnectController"/> class.
    /// </summary>
    /// <param name="quickConnect">Instance of the <see cref="IQuickConnect"/> interface.</param>
    /// <param name="authContext">Instance of the <see cref="IAuthorizationContext"/> interface.</param>
    /// <param name="resetRequests">The waiting "Forgot password" requests (a code typed here may be one of them).</param>
    /// <param name="userManager">The user manager.</param>
    /// <param name="activityManager">The activity log.</param>
    /// <param name="applicationPaths">The application paths, for the households.</param>
    public QuickConnectController(
        IQuickConnect quickConnect,
        IAuthorizationContext authContext,
        IPasswordResetRequests resetRequests,
        IUserManager userManager,
        IActivityManager activityManager,
        IApplicationPaths applicationPaths)
    {
        _quickConnect = quickConnect;
        _authContext = authContext;
        _resetRequests = resetRequests;
        _userManager = userManager;
        _activityManager = activityManager;
        _households = new HomeProfileStore(applicationPaths.ConfigurationDirectoryPath);
    }

    /// <summary>
    /// Gets the current quick connect state.
    /// </summary>
    /// <response code="200">Quick connect state returned.</response>
    /// <returns>Whether Quick Connect is enabled on the server or not.</returns>
    [HttpGet("Enabled")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<bool> GetQuickConnectEnabled()
    {
        return _quickConnect.IsEnabled;
    }

    /// <summary>
    /// Initiate a new quick connect request.
    /// </summary>
    /// <response code="200">Quick connect request successfully created.</response>
    /// <response code="401">Quick connect is not active on this server.</response>
    /// <returns>A <see cref="QuickConnectResult"/> with a secret and code for future use or an error message.</returns>
    [HttpPost("Initiate")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<QuickConnectResult>> InitiateQuickConnect()
    {
        try
        {
            var auth = await _authContext.GetAuthorizationInfo(Request).ConfigureAwait(false);
            return _quickConnect.TryConnect(auth);
        }
        catch (AuthenticationException)
        {
            return Unauthorized("Quick connect is disabled");
        }
    }

    /// <summary>
    /// Attempts to retrieve authentication information.
    /// </summary>
    /// <param name="secret">Secret previously returned from the Initiate endpoint.</param>
    /// <response code="200">Quick connect result returned.</response>
    /// <response code="404">Unknown quick connect secret.</response>
    /// <returns>An updated <see cref="QuickConnectResult"/>.</returns>
    [HttpGet("Connect")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<QuickConnectResult> GetQuickConnectState([FromQuery, Required] string secret)
    {
        try
        {
            return _quickConnect.CheckRequestStatus(secret);
        }
        catch (ResourceNotFoundException)
        {
            return NotFound("Unknown secret");
        }
        catch (AuthenticationException)
        {
            return Unauthorized("Quick connect is disabled");
        }
    }

    /// <summary>
    /// Authorizes a pending quick connect request.
    /// </summary>
    /// <param name="code">Quick connect code to authorize.</param>
    /// <param name="userId">The user the authorize. Access to the requested user is required.</param>
    /// <response code="200">Quick connect result authorized successfully.</response>
    /// <response code="403">Unknown user id, or the caller is a kids profile.</response>
    /// <returns>Boolean indicating if the authorization was successful.</returns>
    [HttpPost("Authorize")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<bool>> AuthorizeQuickConnect([FromQuery, Required] string code, [FromQuery] Guid? userId = null)
    {
        // A kids profile never signs a device in (or approves a reset)
        if (!HouseholdHead.MayAddDevices(_userManager.GetUserById(User.GetUserId()), _households))
        {
            return StatusCode(StatusCodes.Status403Forbidden, HouseholdHead.NotOnKids);
        }

        userId = RequestHelpers.GetUserId(User, userId);

        try
        {
            return await _quickConnect.AuthorizeRequest(userId.Value, code).ConfigureAwait(false);
        }
        catch (AuthenticationException)
        {
            return Unauthorized("Quick connect is disabled");
        }
        catch (ResourceNotFoundException)
        {
            // Not a Quick Connect code: it may be the caller's own "Forgot password" request (the iPhone's Add a Device types those
            // here too). Only one's own: someone else's reset is approved by an administrator in the dashboard, which says so plainly.
            var me = _userManager.GetUserById(User.GetUserId());
            if (me is not null)
            {
                var auth = await _authContext.GetAuthorizationInfo(Request).ConfigureAwait(false);
                var outcome = await PasswordResetApprover.ApproveAsync(
                    _resetRequests,
                    _activityManager,
                    code,
                    me,
                    false,
                    HttpContext.GetNormalizedRemoteIP().ToString(),
                    auth.Device ?? auth.Client ?? "a signed-in device").ConfigureAwait(false);
                if (outcome is { Outcome: PasswordResetApprovalOutcome.Approved or PasswordResetApprovalOutcome.AlreadyApproved })
                {
                    return true;
                }
            }

            throw;
        }
    }
}
