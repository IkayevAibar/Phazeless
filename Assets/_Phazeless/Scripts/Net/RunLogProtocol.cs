using UnityEngine;

namespace Phazeless.Net
{
    /// <summary>Tells the run log (which knows nothing of the network) the protocol's version, for its first line.</summary>
    static class RunLogProtocol
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Tell() => Phazeless.Dungeon.RunLog.Protocol = NetProtocol.Version;
    }
}
