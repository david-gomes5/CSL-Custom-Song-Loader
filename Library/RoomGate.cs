using System;

namespace StageTourCustomSongs.Library
{
    /// <summary>
    /// Decides whether custom songs have to stay hidden right now. Knows nothing about the game, so it can be
    /// tested outside it. A room state that can't be read counts as "not in a room": hiding everything instead
    /// would take custom songs away from solo play whenever a game update breaks the check.
    /// </summary>
    internal sealed class RoomGate
    {
        /// <summary>What changed since the previous <see cref="Poll"/>.</summary>
        internal enum Change { None, Joined, Left }

        private readonly Func<bool> _isInRoom;
        private readonly Action<string> _warn;
        private bool _wasInRoom;
        private bool _failing;

        /// <param name="isInRoom">Reads the room state. May throw when it can't be read.</param>
        /// <param name="warn">Called once each time the state stops being readable, not on every failed read.</param>
        public RoomGate(Func<bool> isInRoom, Action<string> warn)
        {
            _isInRoom = isInRoom;
            _warn = warn;
        }

        /// <summary>True while the player is in an online room. Read live, so it is never a frame behind.</summary>
        public bool InRoom
        {
            get
            {
                try
                {
                    bool inRoom = _isInRoom();
                    _failing = false;
                    return inRoom;
                }
                catch (Exception e)
                {
                    if (!_failing) _warn(e.Message);
                    _failing = true;
                    return false;
                }
            }
        }

        public Change Poll()
        {
            bool now = InRoom;
            if (now == _wasInRoom) return Change.None;
            _wasInRoom = now;
            return now ? Change.Joined : Change.Left;
        }
    }
}
