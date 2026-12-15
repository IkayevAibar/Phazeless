using System.Collections;
using NUnit.Framework.Interfaces;
using Phazeless.Combat;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The characters made in this test (or in every test of this class) fight by these rules,
    /// whatever the project's setting is. On a method it wins over one on the class. Set before
    /// the test's SetUp; afterwards the project's setting is in force again.
    ///
    /// A test without it runs in the mode the game has by default.
    /// </summary>
    [System.AttributeUsage(System.AttributeTargets.Method | System.AttributeTargets.Class)]
    public sealed class InCombatModeAttribute : System.Attribute, IOuterUnityTestAction
    {
        readonly CombatMode _mode;
        public InCombatModeAttribute(CombatMode mode) => _mode = mode;

        public IEnumerator BeforeTest(ITest test)
        {
            CombatSettings.CurrentMode = _mode;
            yield break;
        }

        public IEnumerator AfterTest(ITest test)
        {
            CombatSettings.CurrentMode = CombatSettings.Active.Mode;
            yield break;
        }
    }
}
