using System;
using System.Threading;

namespace Epic_Games_Account_Switcher_Globals
{
    public sealed class SignInAttempt
    {
        private static SignInAttempt _current;

        private readonly CancellationTokenSource _cancellation = new CancellationTokenSource();
        private int _captureClaimed;
        private int _emailSubmitted;
        private int _passwordSubmitted;

        private SignInAttempt(string accountId, DateTime startedUtc)
        {
            AccountId = accountId;
            StartedUtc = startedUtc;
            Token = _cancellation.Token;
        }

        public string Id { get; } = Guid.NewGuid().ToString("N");
        public string AccountId { get; }
        public DateTime StartedUtc { get; }
        public CancellationToken Token { get; }
        public DateTime? SavedUtc { get; internal set; }

        public bool IsCurrent => ReferenceEquals(Volatile.Read(ref _current), this) && !Token.IsCancellationRequested;
        public bool EmailSubmitted => Volatile.Read(ref _emailSubmitted) == 1;
        public bool PasswordSubmitted => Volatile.Read(ref _passwordSubmitted) == 1;

        public static SignInAttempt Current
        {
            get
            {
                var attempt = Volatile.Read(ref _current);
                return attempt != null && attempt.IsCurrent ? attempt : null;
            }
        }

        public static SignInAttempt Begin(string accountId, DateTime? startedUtc = null)
        {
            if (string.IsNullOrWhiteSpace(accountId)) throw new ArgumentException("An attempt needs the selected account.", nameof(accountId));
            var attempt = new SignInAttempt(accountId, startedUtc ?? DateTime.UtcNow);
            Interlocked.Exchange(ref _current, attempt)?._cancellation.Cancel();
            return attempt;
        }

        public void Cancel() => _cancellation.Cancel();

        public bool TryClaimEmail() => IsCurrent && Interlocked.Exchange(ref _emailSubmitted, 1) == 0;
        public bool TryClaimPassword() => IsCurrent && Interlocked.Exchange(ref _passwordSubmitted, 1) == 0;
        public bool TryClaimCapture() => IsCurrent && Interlocked.Exchange(ref _captureClaimed, 1) == 0;
    }
}
