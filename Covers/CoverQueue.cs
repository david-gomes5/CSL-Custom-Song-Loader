using System;
using System.Collections.Generic;
using System.Threading;

namespace StageTourCustomSongs.Covers
{
    /// <summary>
    /// Prepares covers on one background thread. The newest request goes first, so the song you stop on doesn't
    /// wait for the ones you scrolled past. Uses no game types.
    /// </summary>
    internal sealed class CoverQueue
    {
        internal sealed class Result { public string Id, Path, Error; public byte[] Data; }

        private readonly Func<string, byte[]> _prepare;
        private readonly LinkedList<(string id, string path)> _waiting = new();
        private readonly Dictionary<string, LinkedListNode<(string id, string path)>> _nodes = new();
        private readonly Queue<Result> _done = new();
        private Thread _thread;

        public CoverQueue(Func<string, byte[]> prepare) => _prepare = prepare;

        public void Request(string id, string path)
        {
            lock (_waiting)
            {
                if (_nodes.ContainsKey(id)) return;
                _nodes[id] = _waiting.AddFirst((id, path));
                Monitor.Pulse(_waiting);
                if (_thread != null) return;
                _thread = new Thread(Work) { IsBackground = true, Name = "Custom song covers", Priority = ThreadPriority.BelowNormal };
                _thread.Start();
            }
        }

        /// <summary>Moves a cover that is still waiting to the front.</summary>
        public void Hurry(string id)
        {
            lock (_waiting)
            {
                if (!_nodes.TryGetValue(id, out var node) || node == _waiting.First) return;
                _waiting.Remove(node);
                _waiting.AddFirst(node);
            }
        }

        public bool TryTake(out Result result)
        {
            lock (_done) return _done.TryDequeue(out result);
        }

        private void Work()
        {
            for (; ; )
            {
                (string id, string path) job;
                lock (_waiting)
                {
                    while (_waiting.Count == 0) Monitor.Wait(_waiting);
                    job = _waiting.First.Value;
                    _waiting.RemoveFirst();
                    _nodes.Remove(job.id);
                }
                var result = new Result { Id = job.id, Path = job.path };
                try { result.Data = _prepare(job.path); }
                catch (Exception e) { result.Error = e.Message; }
                lock (_done) _done.Enqueue(result);
            }
        }
    }
}
