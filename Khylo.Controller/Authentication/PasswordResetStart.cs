using System;

namespace Khylo.Controller.Authentication;

/// <summary>A new request, as the sign-in page gets it.</summary>
/// <param name="Code">The code to read out to the approver.</param>
/// <param name="Secret">What the sign-in page uses to follow the request and set the password.</param>
/// <param name="ExpiresAt">When it runs out.</param>
public sealed record PasswordResetStart(string Code, string Secret, DateTime ExpiresAt);
