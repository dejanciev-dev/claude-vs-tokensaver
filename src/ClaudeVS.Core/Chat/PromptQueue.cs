using System;
using System.Collections.Generic;
using System.Linq;

namespace ClaudeVS.Core.Chat
{
    /// <summary>
    /// The prompts sent to Claude Code whose turn hasn't ended, in order (Phase 140). There isn't one result per
    /// prompt: one sent during a tool call joins the running turn, and those that waited behind plain text run together
    /// (probed with 2.1.358). Claude Code says which with <c>command_lifecycle</c>, sent before the turn's <c>init</c>
    /// or in the middle of it. Without those (an older version), each result ends the first prompt, as before.
    /// </summary>
    public sealed class PromptQueue<T> where T : class
    {
        private sealed class Entry { public string Id; public T Item; public bool Running; }
        private readonly List<Entry> _entries = new List<Entry>();
        private bool _told; // Claude Code says when it starts a prompt

        public int Count => _entries.Count;

        /// <summary>Claude Code says itself when it starts on a prompt (<see cref="Started"/>).</summary>
        public bool SaysStarts => _told;

        /// <summary>The prompt whose turn runs, or is the next to; null when there is none.</summary>
        public T Current => (_entries.FirstOrDefault(e => e.Running) ?? _entries.FirstOrDefault())?.Item;

        public IEnumerable<T> Items => _entries.Select(e => e.Item);

        /// <summary>A prompt goes out with this id.</summary>
        public void Add(string id, T item) => _entries.Add(new Entry { Id = id, Item = item });

        /// <summary>
        /// Claude Code starts on the prompt with this id. <c>Item</c> is null for one that isn't ours; <c>Into</c> is the
        /// prompt whose turn it joined (it has none of its own then), or null when its own turn starts.
        /// </summary>
        public (T Item, T Into) Started(string id)
        {
            var entry = id == null ? null : _entries.Find(e => e.Id == id);
            if (entry == null) return (null, null);
            _told = true;
            if (entry.Running) return (null, null); // said twice
            var running = _entries.Find(e => e.Running);
            if (running == null) { entry.Running = true; return (entry.Item, null); }
            _entries.Remove(entry);
            return (entry.Item, running.Item);
        }

        /// <summary>
        /// A turn starts (<c>init</c>). True when it is none of our prompts': Claude Code began it itself, as when a
        /// background task finished. <paramref name="own"/> then stands for it until its result.
        /// </summary>
        public bool TurnStarted(Func<T> own)
        {
            if (_entries.Any(e => e.Running) || (!_told && _entries.Count > 0)) return false;
            _entries.Insert(0, new Entry { Item = own(), Running = true });
            return true;
        }

        /// <summary>A result: the prompt whose turn ended, no longer in the queue. Null when none was running.</summary>
        public T Ended()
        {
            var entry = _entries.Find(e => e.Running) ?? (_told ? null : _entries.FirstOrDefault());
            if (entry == null) return null;
            _entries.Remove(entry);
            return entry.Item;
        }

        /// <summary>Drops the prompt with this id if Claude hasn't started on it; the prompt, or null.</summary>
        public T TakenBack(string id)
        {
            var entry = id == null ? null : _entries.Find(e => e.Id == id && !e.Running);
            if (entry == null) return null;
            _entries.Remove(entry);
            return entry.Item;
        }

        /// <summary>A prompt that could not be sent: no turn will come of it.</summary>
        public void Remove(T item) => _entries.RemoveAll(e => ReferenceEquals(e.Item, item));

        /// <summary>The process ended: a new one may say less, or more.</summary>
        public void Clear() { _entries.Clear(); _told = false; }
    }
}
