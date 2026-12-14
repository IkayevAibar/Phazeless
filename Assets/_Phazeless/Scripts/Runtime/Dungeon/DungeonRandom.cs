namespace Phazeless.Dungeon
{
    /// <summary>
    /// The dungeon's own random numbers: SplitMix64, integers only. The same seed gives the
    /// same sequence on every machine and in every run (no UnityEngine.Random, no clock).
    /// </summary>
    public struct DungeonRandom
    {
        ulong _state;

        public DungeonRandom(int seed)
        {
            _state = unchecked((ulong)(uint)seed * 0x9E3779B97F4A7C15UL + 0xD1B54A32D192ED03UL);
        }

        public ulong NextULong()
        {
            unchecked
            {
                ulong z = _state += 0x9E3779B97F4A7C15UL;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        /// <summary>A whole number from <paramref name="min"/> to <paramref name="maxInclusive"/>.</summary>
        public int Range(int min, int maxInclusive)
        {
            if (maxInclusive <= min) return min;
            ulong span = (ulong)((long)maxInclusive - min + 1);
            return (int)((long)min + (long)(NextULong() % span));
        }

        /// <summary>True with a chance of <paramref name="percent"/> in 100.</summary>
        public bool Chance(int percent) => Range(0, 99) < percent;

        /// <summary>Shuffles the list in place (Fisher-Yates).</summary>
        public void Shuffle<T>(System.Collections.Generic.IList<T> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = Range(0, i);
                var t = list[i];
                list[i] = list[j];
                list[j] = t;
            }
        }

        /// <summary>A seed derived from this one and a few numbers, without touching the sequence.</summary>
        public static int Derive(int seed, int a, int b = 0)
        {
            var r = new DungeonRandom(unchecked(seed * 31 + a * 1000003 + b * 7919));
            return unchecked((int)r.NextULong());
        }
    }
}
