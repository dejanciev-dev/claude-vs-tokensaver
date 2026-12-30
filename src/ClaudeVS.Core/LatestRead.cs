using System;
using System.Threading;
using System.Threading.Tasks;

namespace ClaudeVS.Core
{
    /// <summary>
    /// Something read in the background while the question keeps changing, as the entries of a folder while its path is
    /// typed (Phase 149, issue #114): it is read once no newer question came for a moment, one at a time, and only the
    /// newest question's answer counts. <see cref="AskAsync"/> and <see cref="Cancel"/> are called from one thread.
    /// </summary>
    public sealed class LatestRead<TQuestion, TAnswer>
    {
        private readonly Func<TQuestion, TAnswer> _read;
        private readonly int _pauseMs;
        private readonly SemaphoreSlim _one = new SemaphoreSlim(1);
        private int _newest;

        public LatestRead(Func<TQuestion, TAnswer> read, int pauseMs)
        {
            _read = read;
            _pauseMs = pauseMs;
        }

        /// <summary>A question asked and not answered yet.</summary>
        public bool Waiting { get; private set; }

        /// <summary>Drops what was asked: its answer is no longer wanted.</summary>
        public void Cancel()
        {
            Interlocked.Increment(ref _newest);
            Waiting = false;
        }

        /// <summary>The answer, or <c>Latest</c> false when another question came (or <see cref="Cancel"/>) before it was there.</summary>
        public async Task<(bool Latest, TAnswer Answer)> AskAsync(TQuestion question)
        {
            int mine = Interlocked.Increment(ref _newest);
            Waiting = true;
            try
            {
                // Everything up to the answer off the caller's thread
                var answer = await Task.Run(async () =>
                {
                    await Task.Delay(_pauseMs).ConfigureAwait(false);
                    if (mine != Volatile.Read(ref _newest)) return default;
                    await _one.WaitAsync().ConfigureAwait(false); // a slow folder doesn't take a thread for every pause in typing
                    try { return mine != Volatile.Read(ref _newest) ? default : (Read: true, Value: _read(question)); }
                    finally { _one.Release(); }
                });
                return mine == Volatile.Read(ref _newest) && answer.Read ? (true, answer.Value) : (false, default);
            }
            finally { if (mine == Volatile.Read(ref _newest)) Waiting = false; }
        }
    }
}
