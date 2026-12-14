using System.Runtime.CompilerServices;

// The PlayMode tests make the dungeon generator fail on purpose (DungeonGenerator.FailForTests).
[assembly: InternalsVisibleTo("Phazeless.Tests.PlayMode")]
