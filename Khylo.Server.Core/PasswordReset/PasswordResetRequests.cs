using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using Khylo.Controller.Authentication;
using Khylo.Controller.QuickConnect;

namespace Khylo.Server.Core.PasswordReset;

/// <summary>
/// The requests behind "Forgot password" by approval (see <see cref="IPasswordResetRequests"/> and Docs/SIGN_IN.md). Kept in
/// memory only.
/// </summary>
public sealed class PasswordResetRequests : IPasswordResetRequests
{
    // Like a Quick Connect code: six letters and digits, about 2.2 billion possibilities
    private const string CodeAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private const int CodeLength = 6;
    private const int MaxWaitingPerAccount = 3;
    private const int MaxStartsPerAddress = 5;

    private static readonly TimeSpan _toApprove = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan _toChoosePassword = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan _startWindow = TimeSpan.FromMinutes(15);

    private readonly IQuickConnect? _quickConnect;
    private readonly object _lock = new();
    private readonly List<Entry> _entries = [];
    private readonly Dictionary<string, List<DateTime>> _starts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Initializes a new instance of the <see cref="PasswordResetRequests"/> class.
    /// </summary>
    /// <param name="quickConnect">Quick Connect, so a reset code is never the same as a Quick Connect code that is waiting.</param>
    public PasswordResetRequests(IQuickConnect? quickConnect = null)
    {
        _quickConnect = quickConnect;
    }

    /// <summary>
    /// Gets the clock (tests move it on).
    /// </summary>
    internal Func<DateTime> Now { get; init; } = () => DateTime.UtcNow;

    /// <inheritdoc />
    public PasswordResetStart? Start(Guid? userId, string userName, string fromDevice, string fromAddress)
    {
        var now = Now();
        lock (_lock)
        {
            Prune(now);

            // Someone asking over and over from one address can't fill the administrators' list
            var starts = _starts.TryGetValue(fromAddress, out var list) ? list : _starts[fromAddress] = [];
            starts.RemoveAll(t => now - t > _startWindow);
            if (starts.Count >= MaxStartsPerAddress)
            {
                return null;
            }

            starts.Add(now);

            // At most three waiting per account; a fourth replaces the oldest
            if (userId is { } id)
            {
                var waiting = _entries.Where(e => e.UserId is { } owner && owner.Equals(id) && e.ApprovedBy is null).OrderBy(e => e.RequestedAt).ToList();
                foreach (var old in waiting.Take(Math.Max(0, waiting.Count - (MaxWaitingPerAccount - 1))))
                {
                    _entries.Remove(old);
                }
            }

            var entry = new Entry
            {
                Id = Guid.NewGuid(),
                Code = NewCode(),
                Secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                UserId = userId,
                UserName = userName,
                RequestedAt = now,
                ExpiresAt = now + _toApprove,
                FromDevice = fromDevice,
                FromAddress = fromAddress
            };
            _entries.Add(entry);
            return new PasswordResetStart(entry.Code, entry.Secret, entry.ExpiresAt);
        }
    }

    /// <inheritdoc />
    public PasswordResetStage StageOf(string secret)
    {
        lock (_lock)
        {
            Prune(Now());
            var entry = BySecret(secret);
            return entry is null ? PasswordResetStage.Gone : entry.ApprovedBy is null ? PasswordResetStage.Waiting : PasswordResetStage.Approved;
        }
    }

    /// <inheritdoc />
    public PasswordResetApproval Approve(string code, Guid approverId, bool approverIsAdministrator, string approverName)
    {
        var now = Now();
        code = (code ?? string.Empty).Trim().ToUpperInvariant();
        lock (_lock)
        {
            Prune(now);

            // A request that can never be approved, or someone else's for an approver who isn't an administrator, isn't there
            var entry = _entries.FirstOrDefault(e => e.UserId is not null && string.Equals(e.Code, code, StringComparison.Ordinal));
            if (entry is null || (!approverIsAdministrator && !(entry.UserId is { } owner && owner.Equals(approverId))))
            {
                return new PasswordResetApproval(PasswordResetApprovalOutcome.NotFound, null);
            }

            if (entry.ApprovedBy is not null)
            {
                return new PasswordResetApproval(PasswordResetApprovalOutcome.AlreadyApproved, Info(entry));
            }

            entry.ApprovedBy = approverName;
            entry.ExpiresAt = now + _toChoosePassword;
            return new PasswordResetApproval(PasswordResetApprovalOutcome.Approved, Info(entry));
        }
    }

    /// <inheritdoc />
    public PasswordResetRequestInfo? Approved(string secret)
    {
        lock (_lock)
        {
            Prune(Now());
            var entry = BySecret(secret);
            return entry is { ApprovedBy: not null, UserId: not null } ? Info(entry) : null;
        }
    }

    /// <inheritdoc />
    public PasswordResetRequestInfo? Take(string secret)
    {
        lock (_lock)
        {
            Prune(Now());
            var entry = BySecret(secret);
            if (entry is not { ApprovedBy: not null, UserId: not null })
            {
                return null;
            }

            _entries.Remove(entry);
            return Info(entry);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<PasswordResetRequestInfo> Waiting()
    {
        lock (_lock)
        {
            Prune(Now());
            return _entries.Where(e => e.UserId is not null && e.ApprovedBy is null).OrderByDescending(e => e.RequestedAt).Select(Info).ToList();
        }
    }

    /// <inheritdoc />
    public bool Deny(Guid id)
    {
        lock (_lock)
        {
            return _entries.RemoveAll(e => e.Id.Equals(id) && e.UserId is not null) > 0;
        }
    }

    /// <inheritdoc />
    public bool IsCodeInUse(string code)
    {
        lock (_lock)
        {
            Prune(Now());
            return _entries.Any(e => string.Equals(e.Code, code, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static PasswordResetRequestInfo Info(Entry entry)
        => new(entry.Id, entry.UserId ?? Guid.Empty, entry.UserName, entry.RequestedAt, entry.FromDevice, entry.FromAddress, entry.ApprovedBy);

    // Never the same as an open reset code or a waiting Quick Connect code
    private string NewCode()
    {
        while (true)
        {
            var code = RandomNumberGenerator.GetString(CodeAlphabet, CodeLength);
            if (!_entries.Any(e => e.Code == code) && _quickConnect?.IsCodeInUse(code) != true)
            {
                return code;
            }
        }
    }

    // The secret is 64 hex characters; anything else is no request (and is compared in constant time)
    private Entry? BySecret(string secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return null;
        }

        var given = System.Text.Encoding.ASCII.GetBytes(secret.ToUpperInvariant());
        return _entries.FirstOrDefault(e => CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(e.Secret), given));
    }

    private void Prune(DateTime now)
    {
        _entries.RemoveAll(e => e.ExpiresAt <= now);
        foreach (var address in _starts.Where(p => p.Value.All(t => now - t > _startWindow)).Select(p => p.Key).ToList())
        {
            _starts.Remove(address);
        }
    }

    private sealed class Entry
    {
        public Guid Id { get; init; }

        public string Code { get; init; } = string.Empty;

        public string Secret { get; init; } = string.Empty;

        // Null for a request that can never be approved
        public Guid? UserId { get; init; }

        public string UserName { get; init; } = string.Empty;

        public DateTime RequestedAt { get; init; }

        public DateTime ExpiresAt { get; set; }

        public string FromDevice { get; init; } = string.Empty;

        public string FromAddress { get; init; } = string.Empty;

        public string? ApprovedBy { get; set; }
    }
}
