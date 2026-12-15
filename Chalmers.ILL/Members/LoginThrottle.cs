using System;
using System.Collections.Generic;
using System.Linq;

namespace Chalmers.ILL.Members
{
    // Limits password attempts in memory (single instance, see CLAUDE.md). Used by the login and by
    // the password change's check of the current password. A restart clears everything, which is
    // fine for what this is for.
    //
    // Two limits, both within Window:
    // - MaxPerLoginAndAddress attempts for one login name from one address. A per-name limit alone
    //   would let anyone keep a colleague out by typing wrong passwords for their name.
    // - MaxPerAddress attempts from one address, over all names. It does not apply to a name that
    //   has logged in from that address before (within RememberFor), so someone behind the same
    //   NAT (campus, VPN) who uses up the address limit doesn't keep out the colleagues there.
    //
    // TryBegin counts the attempt in the same step as it checks the limits, so requests sent in
    // parallel can't all get past the check before any of them has been counted. A login that
    // succeeds takes its attempt back.
    public class LoginThrottle
    {
        public const int MaxPerLoginAndAddress = 10;
        public const int MaxPerAddress = 100;
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
        public static readonly TimeSpan RememberFor = TimeSpan.FromDays(30);

        // Upper bound on the keys kept, for the attempts and for the remembered logins each.
        // Expired ones are pruned at most once a minute; if that isn't enough, the oldest go.
        public const int MaxKeys = 10000;
        private static readonly TimeSpan PruneEvery = TimeSpan.FromMinutes(1);

        private readonly Func<DateTime> _now;
        private readonly Dictionary<string, List<DateTime>> _attempts = new Dictionary<string, List<DateTime>>();
        private readonly Dictionary<string, DateTime> _succeeded = new Dictionary<string, DateTime>();
        private readonly object _lock = new object();
        private DateTime _lastPrune = DateTime.MinValue;

        public LoginThrottle(Func<DateTime> now = null)
        {
            _now = now ?? (() => DateTime.UtcNow);
        }

        public int KeyCount
        {
            get { lock (_lock) return _attempts.Count + _succeeded.Count; }
        }

        // True, and the attempt counted, if the password may be tried; false if a limit is reached.
        public bool TryBegin(string address, string login)
        {
            lock (_lock)
            {
                var now = _now();
                var pair = PairKey(address, login);
                var addressKey = AddressKey(address);
                var known = IsKnown(pair, now);

                if (Count(pair, now) >= MaxPerLoginAndAddress)
                    return false;
                if (!known && Count(addressKey, now) >= MaxPerAddress)
                    return false;

                Add(pair, now);
                if (!known)
                    Add(addressKey, now);
                if (_attempts.Count > MaxKeys || _succeeded.Count > MaxKeys)
                    Shrink(now);
                return true;
            }
        }

        public void Succeeded(string address, string login)
        {
            lock (_lock)
            {
                var now = _now();
                var pair = PairKey(address, login);
                if (!IsKnown(pair, now) && _attempts.TryGetValue(AddressKey(address), out var times) && times.Count > 0)
                    times.RemoveAt(times.Count - 1);
                _attempts.Remove(pair);
                _succeeded[pair] = now;
            }
        }

        private static string PairKey(string address, string login) => (address ?? "") + "|" + (login ?? "").Trim().ToLowerInvariant();

        // An address can't contain "|", so this can't be mistaken for a pair's key.
        private static string AddressKey(string address) => "|" + (address ?? "");

        private bool IsKnown(string pair, DateTime now) =>
            _succeeded.TryGetValue(pair, out var at) && now - at < RememberFor;

        private void Add(string key, DateTime now)
        {
            if (!_attempts.TryGetValue(key, out var times))
                _attempts[key] = times = new List<DateTime>();
            times.Add(now);
        }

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
                foreach (var key in _succeeded.Where(kv => now - kv.Value >= RememberFor).Select(kv => kv.Key).ToList())
                    _succeeded.Remove(key);
            }

            // Still too many live keys: keep the most recently active ones, down to 90 % of the cap,
            // so this doesn't run again on the very next attempt.
            if (_attempts.Count > MaxKeys)
                foreach (var key in _attempts.Where(kv => kv.Value.Count > 0).OrderBy(kv => kv.Value[kv.Value.Count - 1])
                             .Take(_attempts.Count - MaxKeys * 9 / 10).Select(kv => kv.Key).ToList())
                    _attempts.Remove(key);
            if (_succeeded.Count > MaxKeys)
                foreach (var key in _succeeded.OrderBy(kv => kv.Value).Take(_succeeded.Count - MaxKeys * 9 / 10).Select(kv => kv.Key).ToList())
                    _succeeded.Remove(key);
        }
    }
}
