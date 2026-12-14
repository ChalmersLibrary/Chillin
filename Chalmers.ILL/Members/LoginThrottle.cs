using System;
using System.Collections.Generic;
using System.Linq;

namespace Chalmers.ILL.Members
{
    // Limits password attempts in memory (single instance, see CLAUDE.md): at most
    // MaxPerLoginAndAddress attempts for one login name from one address within Window. A login
    // that succeeds clears its own count. A restart clears everything, which is fine for what this
    // is for.
    //
    // Counted per login name *and* address. A per-name limit would let anyone keep a colleague out
    // by typing wrong passwords for their name. A per-address limit would let one person keep out
    // everyone behind the same NAT (campus, VPN).
    //
    // TryBegin counts the attempt in the same step as it checks the limit, so requests sent in
    // parallel can't all get past the check before any of them has been counted.
    public class LoginThrottle
    {
        public const int MaxPerLoginAndAddress = 10;
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

        // Upper bound on the keys kept. Expired ones are pruned at most once a minute; if that
        // isn't enough, the keys whose last attempt is oldest are dropped.
        public const int MaxKeys = 10000;
        private static readonly TimeSpan PruneEvery = TimeSpan.FromMinutes(1);

        private readonly Func<DateTime> _now;
        private readonly Dictionary<string, List<DateTime>> _attempts = new Dictionary<string, List<DateTime>>();
        private readonly object _lock = new object();
        private DateTime _lastPrune = DateTime.MinValue;

        public LoginThrottle(Func<DateTime> now = null)
        {
            _now = now ?? (() => DateTime.UtcNow);
        }

        public int KeyCount
        {
            get { lock (_lock) return _attempts.Count; }
        }

        // True, and the attempt counted, if the password may be tried; false if the limit is reached.
        public bool TryBegin(string address, string login)
        {
            lock (_lock)
            {
                var now = _now();
                var key = Key(address, login);
                if (Count(key, now) >= MaxPerLoginAndAddress)
                    return false;

                if (!_attempts.TryGetValue(key, out var times))
                    _attempts[key] = times = new List<DateTime>();
                times.Add(now);
                if (_attempts.Count > MaxKeys)
                    Shrink(now);
                return true;
            }
        }

        public void Succeeded(string address, string login)
        {
            lock (_lock)
                _attempts.Remove(Key(address, login));
        }

        private static string Key(string address, string login) => (address ?? "") + "|" + (login ?? "").Trim().ToLowerInvariant();

        private int Count(string key, DateTime now)
        {
            if (!_attempts.TryGetValue(key, out var times))
                return 0;
            times.RemoveAll(t => now - t >= Window);
            if (times.Count == 0)
                _attempts.Remove(key);
            return times.Count;
        }

        private void Shrink(DateTime now)
        {
            if (now - _lastPrune >= PruneEvery)
            {
                _lastPrune = now;
                foreach (var key in _attempts.Keys.ToList())
                    Count(key, now);
            }
            if (_attempts.Count <= MaxKeys)
                return;

            // Still too many live keys: keep the most recently active ones, down to 90 % of the cap,
            // so this doesn't run again on the very next attempt.
            var drop = _attempts.Count - MaxKeys * 9 / 10;
            foreach (var key in _attempts.OrderBy(kv => kv.Value[kv.Value.Count - 1]).Take(drop).Select(kv => kv.Key).ToList())
                _attempts.Remove(key);
        }
    }
}
