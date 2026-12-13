using System.Runtime.CompilerServices;

// The PlayMode tests feed the host hand-made intent packets (NetCharacter.ReceiveIntent).
[assembly: InternalsVisibleTo("Phazeless.Tests.PlayMode")]
