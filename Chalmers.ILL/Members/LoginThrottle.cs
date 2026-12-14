using System;
using System.Collections.Generic;
using System.Linq;

namespace Chalmers.ILL.Members
{
    // Counts failed logins in memory (single instance, see CLAUDE.md) and says when to stop trying
    // passwords: after MaxPerLogin failures for one login name, from anywhere, or MaxPerAddress
    // from one address, within Window. A login that succeeds clears its own count. A restart
    // clears everything, which is fine for what this is for.
    public class LoginThrottle
    {
        public const int MaxPerLogin = 10;
        public const int MaxPerAddress = 30;
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

        private const int MaxKeys = 10000;

        private readonly Func<DateTime> _now;
        private readonly Dictionary<string, List<DateTime>> _failures = new Dictionary<string, List<DateTime>>();
        private readonly object _lock = new object();

        public LoginThrottle(Func<DateTime> now = null)
        {
            _now = now ?? (() => DateTime.UtcNow);
        }

        public bool IsBlocked(string address, string login)
        {
            lock (_lock)
            {
                var now = _now();
                return Count(LoginKey(login), now) >= MaxPerLogin || Count(AddressKey(address), now) >= MaxPerAddress;
            }
        }

        public void Failed(string address, string login)
        {
            lock (_lock)
            {
                var now = _now();
                if (_failures.Count > MaxKeys)
                    Prune(now);
                Add(LoginKey(login), now);
                Add(AddressKey(address), now);
            }
        }

        public void Succeeded(string login)
        {
            lock (_lock)
                _failures.Remove(LoginKey(login));
        }

        private static string LoginKey(string login) => "login:" + (login ?? "").Trim().ToLowerInvariant();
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

        private void Prune(DateTime now)
        {
            foreach (var key in _failures.Keys.ToList())
                Count(key, now);
        }
    }
}
