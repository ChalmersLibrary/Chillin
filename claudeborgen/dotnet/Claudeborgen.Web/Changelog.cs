using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Claudeborgen
{
    // The app's changelog is one file in the repo (DESIGN.md, "Changelog"): hand-written entries and
    // the ones the runner commits when a conversation is marked done, so an entry travels with the
    // code through every environment. Newest first in the file, by convention; rendering sorts by
    // date anyway, so the order a human happens to write them in doesn't matter.
    public class ChangelogEntry
    {
        public string Date { get; set; }
        public string Version { get; set; }
        public List<string> Items { get; set; } = new List<string>();

        // Set on entries the runner wrote for a conversation; lets the page tell which done
        // conversations are already in the deployed file.
        public int? ConversationId { get; set; }

        // Work the owner chose to leave out of the changelog. The entry is still written - it's how
        // the runner and the page know the work is in, and it keeps the number taken - but not shown.
        public bool Hidden { get; set; }
    }

    // One day on the start page: every entry with that date, as one.
    public class ChangelogDay
    {
        public string Date { get; set; }
        public string Version { get; set; }
        public List<ChangelogLine> Lines { get; set; } = new List<ChangelogLine>();
    }

    public class ChangelogLine
    {
        public string Text { get; set; }
        public int? ConversationId { get; set; }

        // Not in the file: a done conversation whose entry isn't in this deployment's file yet
        // (committed but not deployed here, or - in a fake mode - never committed at all).
        public bool Pending { get; set; }
        public bool Fake { get; set; }
    }

    public static class ChangelogFile
    {
        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
        };

        // A missing file is an empty changelog. A broken one throws: it's checked into the repo and
        // covered by a test, so it should never reach a server broken.
        public static List<ChangelogEntry> Load(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return new List<ChangelogEntry>();

            return JsonSerializer.Deserialize<List<ChangelogEntry>>(File.ReadAllText(path), Json) ?? new List<ChangelogEntry>();
        }

        // File entries plus done conversations not yet in the file, one entry per day, newest
        // first. Within a day the lines keep their relative order (OrderByDescending and GroupBy
        // are stable), with the pending ones first since they're the newest news. Hidden entries,
        // and done conversations left out of the changelog, are not shown.
        public static List<ChangelogDay> Merge(IEnumerable<ChangelogEntry> fileEntries, IEnumerable<Conversation> doneConversations, bool fakeMode)
        {
            var file = fileEntries.ToList();
            var inFile = new HashSet<int>(file.Where(e => e.ConversationId != null).Select(e => e.ConversationId.Value));

            var pending = doneConversations
                .Where(c => !inFile.Contains(c.Id) && !c.LeaveOutOfChangelog)
                .OrderByDescending(c => c.DoneAt)
                .Select(c => (
                    Date: (c.DoneAt ?? c.CreatedAt).ToString("yyyy-MM-dd"),
                    Version: (string)null,
                    Lines: new List<ChangelogLine> { new ChangelogLine
                    {
                        Text = c.ChangelogText ?? c.Title,
                        ConversationId = c.Id,
                        Pending = true,
                        Fake = fakeMode || (c.ChangelogCommit?.StartsWith(FakeClaude.FakeCommitPrefix) ?? false),
                    } }));

            var fromFile = file
                .Where(e => !e.Hidden)
                .Select(e => (
                    e.Date,
                    e.Version,
                    Lines: (e.Items ?? new List<string>()).Select(i => new ChangelogLine { Text = i, ConversationId = e.ConversationId }).ToList()));

            return pending.Concat(fromFile)
                .OrderByDescending(e => e.Date, StringComparer.Ordinal)
                .GroupBy(e => e.Date)
                .Select(day => new ChangelogDay
                {
                    Date = day.Key,
                    Version = string.Join(", ", day.Select(e => e.Version).Where(v => !string.IsNullOrEmpty(v)).Distinct()) is var v && v.Length > 0 ? v : null,
                    Lines = day.SelectMany(e => e.Lines).ToList(),
                })
                .Where(day => day.Lines.Count > 0)
                .ToList();
        }
    }
}
