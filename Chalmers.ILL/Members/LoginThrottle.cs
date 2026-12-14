using System;
using System.Collections.Generic;
using System.Linq;

namespace Chalmers.ILL.Members
{
    // Counts failed logins in memory (single instance, see CLAUDE.md) and says when to stop trying
    // passwords: after MaxPerLoginAndAddress failures for one login name from one address, or
    // MaxPerAddress from one address whatever the names, within Window. A login that succeeds clears
    // its own count. A restart clears everything, which is fine for what this is for.
    //
    // Counted per login name *and* address, not per name alone: a per-name limit would let anyone
    // keep a colleague out by typing wrong passwords for their name. The per-address limit is set
    // high, because many people share one address behind a NAT (campus, VPN).
    public class LoginThrottle
    {
        public const int MaxPerLoginAndAddress = 10;
        public const int MaxPerAddress = 100;
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

        // Upper bound on the keys kept. Expired ones are pruned at most once a minute; if that
        // isn't enough, the keys whose last failure is oldest are dropped.
        public const int MaxKeys = 10000;
        private static readonly TimeSpan PruneEvery = TimeSpan.FromMinutes(1);

        private readonly Func<DateTime> _now;
        private readonly Dictionary<string, List<DateTime>> _failures = new Dictionary<string, List<DateTime>>();
        private readonly object _lock = new object();
        private DateTime _lastPrune = DateTime.MinValue;

        public LoginThrottle(Func<DateTime> now = null)
        {
            _now = now ?? (() => DateTime.UtcNow);
        }

        public int KeyCount
        {
            get { lock (_lock) return _failures.Count; }
        }

        public bool IsBlocked(string address, string login)
        {
            lock (_lock)
            {
                var now = _now();
                return Count(PairKey(address, login), now) >= MaxPerLoginAndAddress || Count(AddressKey(address), now) >= MaxPerAddress;
            }
        }

        public void Failed(string address, string login)
        {
            lock (_lock)
            {
                var now = _now();
                Add(PairKey(address, login), now);
                Add(AddressKey(address), now);
                if (_failures.Count > MaxKeys)
                    Shrink(now);
            }
        }

        public void Succeeded(string address, string login)
        {
            lock (_lock)
                _failures.Remove(PairKey(address, login));
        }

        private static string PairKey(string address, string login) => "pair:" + (address ?? "") + "|" + (login ?? "").Trim().ToLowerInvariant();
        private static string AddressKey(string address) => "address:" + (address ?? "");

        private int Count(string key, DateTime now)
        {
            if (!_failures.TryGetValue(key, out var times))
                return 0;
            times.RemoveAll(t => now - t >= Window);
            if (times.Count == 0)
                _failures.Remove(key);
            return times.Count;
        }

        private void Add(string key, DateTime now)
        {
            if (!_failures.TryGetValue(key, out var times))
                _failures[key] = times = new List<DateTime>();
            times.Add(now);
        }

        private void Shrink(DateTime now)
        {
            if (now - _lastPrune >= PruneEvery)
            {
                _lastPrune = now;
                foreach (var key in _failures.Keys.ToList())
                    Count(key, now);
            }
            if (_failures.Count <= MaxKeys)
                return;

            // Still too many live keys: keep the most recently active ones, down to 90 % of the cap,
            // so this doesn't run again on the very next failure.
            var drop = _failures.Count - MaxKeys * 9 / 10;
            foreach (var key in _failures.OrderBy(kv => kv.Value[kv.Value.Count - 1]).Take(drop).Select(kv => kv.Key).ToList())
                _failures.Remove(key);
        }
    }
}
