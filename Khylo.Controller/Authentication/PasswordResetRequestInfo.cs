using System;

namespace Khylo.Controller.Authentication;

/// <summary>A request, as administrators and the server see it (never with its code).</summary>
/// <param name="Id">Its id.</param>
/// <param name="UserId">The account.</param>
/// <param name="UserName">The account's name.</param>
/// <param name="RequestedAt">When it was asked for.</param>
/// <param name="FromDevice">The device or app it came from.</param>
/// <param name="FromAddress">The address it came from.</param>
/// <param name="ApprovedBy">Who approved it, once approved.</param>
public sealed record PasswordResetRequestInfo(Guid Id, Guid UserId, string UserName, DateTime RequestedAt, string FromDevice, string FromAddress, string? ApprovedBy);
