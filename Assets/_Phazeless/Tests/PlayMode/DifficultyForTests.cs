using NUnit.Framework;
using Phazeless.AI;

namespace Phazeless.Tests
{
    /// <summary>
    /// Every test runs at «Спокойно» (the enemies of before) unless it sets another difficulty
    /// itself: the expectations written before the difficulty table hold as they were, and a test
    /// of the new ways says so (see <see cref="AtDifficultyAttribute"/>). A test that sets another
    /// sets it back (<see cref="AtDifficultyAttribute"/>, or by hand).
    /// </summary>
    [SetUpFixture]
    public sealed class DifficultyForTests
    {
        [OneTimeSetUp]
        public void Calm() => DifficultyTable.Current = Difficulty.Calm;
    }

    /// <summary>The difficulty a test runs at, set before it and back to «Спокойно» after it.</summary>
    [System.AttributeUsage(System.AttributeTargets.Method | System.AttributeTargets.Class)]
    public sealed class AtDifficultyAttribute : System.Attribute, UnityEngine.TestTools.IOuterUnityTestAction
    {
        readonly Difficulty _difficulty;
        public AtDifficultyAttribute(Difficulty difficulty) => _difficulty = difficulty;

        public System.Collections.IEnumerator BeforeTest(NUnit.Framework.Interfaces.ITest test)
        {
            DifficultyTable.Current = _difficulty;
            yield break;
        }

        public System.Collections.IEnumerator AfterTest(NUnit.Framework.Interfaces.ITest test)
        {
            DifficultyTable.Current = Difficulty.Calm;
            yield break;
        }
    }
}
