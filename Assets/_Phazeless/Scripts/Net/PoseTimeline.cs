using UnityEngine;

namespace Phazeless.Net
{
    /// <summary>What a pose snapshot says about the body besides where its bones are.</summary>
    public struct PoseState
    {
        public byte Flags;      // NetProtocol.Pose*
        public float Strength;  // 0..1
        public float GroundHeight;
    }

    public enum PoseSampleResult
    {
        /// <summary>No snapshot yet: nothing was written.</summary>
        None,
        /// <summary>The time asked for lies between two snapshots.</summary>
        Interpolated,
        /// <summary>The time asked for is before the oldest snapshot kept: that one is shown.</summary>
        BeforeFirst,
        /// <summary>The time asked for is at or after the newest snapshot: that one is held (no extrapolation).</summary>
        Starved,
    }

    /// <summary>
    /// The last few snapshots of a set of rigid bodies (one character, or the crates), in time
    /// order, and the pose in between them at any time. A client shows the world a little in the
    /// past (NetProtocol.InterpolationDelay) so that there is normally a snapshot on either side
    /// of the moment it shows, whatever its frame rate and although snapshots arrive in bursts,
    /// late or not at all:
    ///  - a lost snapshot leaves a longer gap that is interpolated across;
    ///  - one that arrives after a newer one is dropped (<see cref="Begin"/> returns -1);
    ///  - if nothing newer has arrived the newest pose is held.
    /// No allocation after construction.
    /// </summary>
    public sealed class PoseTimeline
    {
        public readonly int BodyCount;
        readonly int _capacity;
        readonly bool _carryForward;
        readonly double[] _times;
        readonly Vector3[][] _positions;
        readonly Quaternion[][] _rotations;
        readonly PoseState[] _states;
        int _head = -1; // slot of the newest snapshot
        int _count;

        public int Count => _count;
        public double NewestTime => _count > 0 ? _times[_head] : double.NegativeInfinity;
        public double OldestTime => _count > 0 ? _times[Slot(_count - 1)] : double.NegativeInfinity;

        /// <param name="carryForward">
        /// Start every new snapshot as a copy of the previous one, for streams whose snapshots
        /// are sent in pieces (a piece that gets lost then leaves those bodies where they were).
        /// </param>
        public PoseTimeline(int bodyCount, int capacity = 32, bool carryForward = false)
        {
            BodyCount = bodyCount;
            _capacity = Mathf.Max(2, capacity);
            _carryForward = carryForward;
            _times = new double[_capacity];
            _positions = new Vector3[_capacity][];
            _rotations = new Quaternion[_capacity][];
            _states = new PoseState[_capacity];
            for (int i = 0; i < _capacity; i++)
            {
                _positions[i] = new Vector3[bodyCount];
                _rotations[i] = new Quaternion[bodyCount];
                for (int k = 0; k < bodyCount; k++) _rotations[i][k] = Quaternion.identity;
            }
        }

        int Slot(int age) => (_head - age + _capacity) % _capacity; // age 0 = newest

        public void Clear()
        {
            _head = -1;
            _count = 0;
        }

        /// <summary>
        /// The slot to write the snapshot of <paramref name="time"/> into (<see cref="Positions"/>,
        /// <see cref="Rotations"/>, <see cref="SetState"/>), or -1 if it is older than the newest
        /// one kept. The same time as the newest returns that snapshot's slot again (another piece of it).
        /// </summary>
        public int Begin(double time)
        {
            if (_count > 0)
            {
                if (time < _times[_head]) return -1;
                if (time == _times[_head]) return _head;
            }
            int previous = _head;
            _head = (_head + 1) % _capacity;
            if (_count < _capacity) _count++;
            _times[_head] = time;
            if (_carryForward && previous >= 0)
            {
                System.Array.Copy(_positions[previous], _positions[_head], BodyCount);
                System.Array.Copy(_rotations[previous], _rotations[_head], BodyCount);
            }
            _states[_head] = previous >= 0 ? _states[previous] : default;
            return _head;
        }

        public Vector3[] Positions(int slot) => _positions[slot];
        public Quaternion[] Rotations(int slot) => _rotations[slot];
        public void SetState(int slot, in PoseState state) => _states[slot] = state;

        /// <summary>
        /// The pose at <paramref name="time"/>, written into the given arrays (BodyCount long), and
        /// the state of the snapshot at or before that time.
        /// </summary>
        public PoseSampleResult Sample(double time, Vector3[] positions, Quaternion[] rotations, out PoseState state)
        {
            state = default;
            if (_count == 0) return PoseSampleResult.None;

            // Newest first: the one asked for is nearly always among the latest few.
            int older = -1, newer = -1;
            for (int age = 0; age < _count; age++)
            {
                int slot = Slot(age);
                if (_times[slot] <= time) { older = slot; break; }
                newer = slot;
            }

            if (older < 0)
            {
                Copy(newer, positions, rotations);
                state = _states[newer];
                return PoseSampleResult.BeforeFirst;
            }
            state = _states[older];
            if (newer < 0)
            {
                Copy(older, positions, rotations);
                return PoseSampleResult.Starved;
            }

            double span = _times[newer] - _times[older];
            float t = span > 1e-9 ? (float)((time - _times[older]) / span) : 1f;
            var pa = _positions[older];
            var pb = _positions[newer];
            var ra = _rotations[older];
            var rb = _rotations[newer];
            for (int i = 0; i < BodyCount; i++)
            {
                positions[i] = Vector3.LerpUnclamped(pa[i], pb[i], t);
                rotations[i] = Quaternion.SlerpUnclamped(ra[i], rb[i], t);
            }
            return PoseSampleResult.Interpolated;
        }

        void Copy(int slot, Vector3[] positions, Quaternion[] rotations)
        {
            System.Array.Copy(_positions[slot], positions, BodyCount);
            System.Array.Copy(_rotations[slot], rotations, BodyCount);
        }
    }

    /// <summary>
    /// A client's estimate of the host's simulation clock, from the time stamps of the snapshots
    /// it receives: host time = local time + offset. The offset follows the samples slowly (they
    /// jitter by a frame or two) and jumps when it is far off (first sample, a long stall on
    /// either side). Local time is game time (Time.timeAsDouble), the same kind of clock the
    /// host stamps with.
    /// </summary>
    public sealed class PlayoutClock
    {
        /// <summary>Seconds of error beyond which the estimate jumps instead of drifting.</summary>
        public double SnapThreshold = 0.25;
        /// <summary>Share of the error taken up per sample.</summary>
        public double Gain = 0.05;

        public bool HasSync { get; private set; }
        public double Offset { get; private set; }
        /// <summary>How many times the estimate jumped after the first sample.</summary>
        public int Resyncs { get; private set; }
        /// <summary>The newest host time seen.</summary>
        public double NewestHostTime { get; private set; } = double.NegativeInfinity;

        public void Reset()
        {
            HasSync = false;
            Offset = 0;
            Resyncs = 0;
            NewestHostTime = double.NegativeInfinity;
        }

        public void AddSample(double hostTime, double localTime)
        {
            if (hostTime <= NewestHostTime) return; // another message of a snapshot already counted, or a late one
            NewestHostTime = hostTime;
            double sample = hostTime - localTime;
            if (!HasSync)
            {
                HasSync = true;
                Offset = sample;
                return;
            }
            double error = sample - Offset;
            if (System.Math.Abs(error) > SnapThreshold)
            {
                Offset = sample;
                Resyncs++;
            }
            else
            {
                Offset += error * Gain;
            }
        }

        public double HostTime(double localTime) => localTime + Offset;
    }
}
