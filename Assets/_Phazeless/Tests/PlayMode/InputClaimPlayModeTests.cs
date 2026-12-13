using System.Collections;
using NUnit.Framework;
using Phazeless.Core;
using Phazeless.Net;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// A UI claiming the keyboard and the pointer from the game (PlayerInputReader.ClaimKeyboard /
    /// ClaimPointer): what Read returns under a claim, and that a claim runs out by itself.
    /// No device can be pressed in a batch-mode test, so the frames are made up and passed
    /// through PlayerInputReader.ApplyClaims, which is all Read does to what the devices say.
    /// </summary>
    public class InputClaimPlayModeTests
    {
        static PlayerInputFrame EverythingPressed() => new PlayerInputFrame
        {
            Move = new Vector2(0.6f, -0.8f),
            MouseScreen = new Vector2(123f, 456f),
            MouseDelta = new Vector2(7f, -8f),
            Zoom = 1f,
            Orbit = -1f,
            Run = true,
            AttackHeld = true,
            BlockHeld = true,
            ToggleLimpPressed = true,
            ShoveDebugPressed = true,
        };

        static PlayerInputFrame NothingPressed() => new PlayerInputFrame
        {
            MouseScreen = new Vector2(123f, 456f),
        };

        static void AssertKeyboardPassed(PlayerInputFrame f, string when)
        {
            Assert.AreEqual(new Vector2(0.6f, -0.8f), f.Move, when + ": Move");
            Assert.AreEqual(-1f, f.Orbit, when + ": Orbit");
            Assert.IsTrue(f.Run, when + ": Run");
            Assert.IsTrue(f.ToggleLimpPressed, when + ": ToggleLimp");
            Assert.IsTrue(f.ShoveDebugPressed, when + ": Shove");
        }

        static void AssertKeyboardNeutral(PlayerInputFrame f, string when)
        {
            Assert.AreEqual(Vector2.zero, f.Move, when + ": Move");
            Assert.AreEqual(0f, f.Orbit, when + ": Orbit");
            Assert.IsFalse(f.Run, when + ": Run");
            Assert.IsFalse(f.ToggleLimpPressed, when + ": ToggleLimp");
            Assert.IsFalse(f.ShoveDebugPressed, when + ": Shove");
        }

        static void AssertCursorIsReal(PlayerInputFrame f, string when)
        {
            Assert.AreEqual(new Vector2(123f, 456f), f.MouseScreen, when + ": the cursor position");
        }

        [SetUp]
        public void SetUp() => PlayerInputReader.ReleaseClaims();

        [TearDown]
        public void TearDown() => PlayerInputReader.ReleaseClaims();

        [UnityTest]
        public IEnumerator WithoutAClaim_ReadPassesEverythingOn()
        {
            yield return null;
            Assert.IsFalse(PlayerInputReader.KeyboardClaimed);
            Assert.IsFalse(PlayerInputReader.PointerClaimed);
            for (int frame = 0; frame < 3; frame++)
            {
                var f = PlayerInputReader.ApplyClaims(EverythingPressed());
                AssertKeyboardPassed(f, "no claim");
                AssertCursorIsReal(f, "no claim");
                Assert.AreEqual(new Vector2(7f, -8f), f.MouseDelta);
                Assert.AreEqual(1f, f.Zoom);
                Assert.IsTrue(f.AttackHeld);
                Assert.IsTrue(f.BlockHeld);
                // Read itself: nothing is pressed in a test run, and nothing is made up.
                var read = PlayerInputReader.Read();
                Assert.AreEqual(Vector2.zero, read.Move);
                Assert.IsFalse(read.AttackHeld);
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator AKeyboardClaim_TakesTheKeys_LeavesTheMouse_AndRunsOutByItself()
        {
            yield return null;
            PlayerInputReader.ClaimKeyboard();
            int claimedIn = Time.frameCount;
            Assert.IsTrue(PlayerInputReader.KeyboardClaimed);
            Assert.IsFalse(PlayerInputReader.PointerClaimed, "a keyboard claim took the pointer");
            var f = PlayerInputReader.ApplyClaims(EverythingPressed());
            AssertKeyboardNeutral(f, "claimed");
            AssertCursorIsReal(f, "claimed");
            Assert.AreEqual(new Vector2(7f, -8f), f.MouseDelta, "the mouse movement");
            Assert.AreEqual(1f, f.Zoom, "the wheel");
            Assert.IsTrue(f.AttackHeld, "a keyboard claim took the mouse buttons");
            Assert.IsTrue(f.BlockHeld);
            var read = PlayerInputReader.Read();
            Assert.AreEqual((Vector2)Input.mousePosition, read.MouseScreen, "Read under a claim does not give the real cursor position");

            // The claim was made in OnGUI of one frame; the game reads in Update of the next.
            yield return null;
            Assert.AreEqual(claimedIn + 1, Time.frameCount);
            Assert.IsTrue(PlayerInputReader.KeyboardClaimed, "the claim did not last into the next frame");
            AssertKeyboardNeutral(PlayerInputReader.ApplyClaims(EverythingPressed()), "the frame after the claim");

            // Not claimed again (the UI is gone): the keys are the game's again.
            yield return null;
            Assert.IsFalse(PlayerInputReader.KeyboardClaimed, "the claim did not run out");
            AssertKeyboardPassed(PlayerInputReader.ApplyClaims(EverythingPressed()), "two frames after the claim");

            // Claimed every frame, it holds for as long as that goes on.
            for (int i = 0; i < 5; i++)
            {
                PlayerInputReader.ClaimKeyboard();
                yield return null;
                AssertKeyboardNeutral(PlayerInputReader.ApplyClaims(EverythingPressed()), "claimed every frame");
            }
            PlayerInputReader.ReleaseClaims();
            Assert.IsFalse(PlayerInputReader.KeyboardClaimed);
            AssertKeyboardPassed(PlayerInputReader.ApplyClaims(EverythingPressed()), "released");
        }

        [UnityTest]
        public IEnumerator APointerClaim_TakesPressesThatBeginUnderIt_UntilTheButtonComesUp()
        {
            yield return null;
            PlayerInputReader.ClaimPointer();
            Assert.IsTrue(PlayerInputReader.PointerClaimed);
            Assert.IsFalse(PlayerInputReader.KeyboardClaimed, "a pointer claim took the keyboard");
            var f = PlayerInputReader.ApplyClaims(EverythingPressed());
            Assert.IsFalse(f.AttackHeld, "a click on the UI is an attack");
            Assert.IsFalse(f.BlockHeld, "a right click on the UI is a block");
            Assert.AreEqual(0f, f.Zoom, "the wheel over the UI zooms the camera");
            AssertKeyboardPassed(f, "pointer claimed");
            AssertCursorIsReal(f, "pointer claimed");
            Assert.AreEqual(new Vector2(7f, -8f), f.MouseDelta, "the mouse movement");
            // Asked twice in a frame (the controller and the camera both read): the same answer.
            Assert.IsFalse(PlayerInputReader.ApplyClaims(EverythingPressed()).AttackHeld);

            // The cursor leaves the UI with the button still down: the claim runs out, the press stays the UI's.
            for (int i = 0; i < 4; i++)
            {
                yield return null;
                f = PlayerInputReader.ApplyClaims(EverythingPressed());
                Assert.IsFalse(f.AttackHeld, $"frame {i + 1} after the claim: a press that began on the UI became an attack");
                Assert.IsFalse(f.BlockHeld);
            }
            Assert.IsFalse(PlayerInputReader.PointerClaimed, "the claim did not run out");
            Assert.AreEqual(1f, f.Zoom, "the wheel stayed claimed");

            // Up, and down again over the game: now it is an attack.
            yield return null;
            f = PlayerInputReader.ApplyClaims(NothingPressed());
            Assert.IsFalse(f.AttackHeld);
            yield return null;
            f = PlayerInputReader.ApplyClaims(EverythingPressed());
            Assert.IsTrue(f.AttackHeld, "a press over the game after the UI let go is not an attack");
            Assert.IsTrue(f.BlockHeld);
        }

        [UnityTest]
        public IEnumerator APressThatBeganOverTheGame_StaysTheGames_WhenTheCursorCrossesTheUi()
        {
            yield return null;
            Assert.IsTrue(PlayerInputReader.ApplyClaims(EverythingPressed()).AttackHeld);
            // An attack in full swing; the cursor passes over a panel, which claims the pointer.
            for (int i = 0; i < 4; i++)
            {
                yield return null;
                PlayerInputReader.ClaimPointer();
                var f = PlayerInputReader.ApplyClaims(EverythingPressed());
                Assert.IsTrue(f.AttackHeld, $"frame {i + 1} over the UI: the attack was cut short");
                Assert.IsTrue(f.BlockHeld);
                Assert.AreEqual(0f, f.Zoom);
            }
            // Let go and pressed again while still over the panel: that one is the panel's.
            yield return null;
            PlayerInputReader.ClaimPointer();
            Assert.IsFalse(PlayerInputReader.ApplyClaims(NothingPressed()).AttackHeld);
            yield return null;
            PlayerInputReader.ClaimPointer();
            Assert.IsFalse(PlayerInputReader.ApplyClaims(EverythingPressed()).AttackHeld, "a new press over the UI is an attack");

            // Nobody read for a while (no character, no camera target) with the button down: what
            // is seen then is taken as a new press, the UI's if it has the pointer.
            PlayerInputReader.ReleaseClaims();
            yield return null;
            Assert.IsTrue(PlayerInputReader.ApplyClaims(EverythingPressed()).AttackHeld);
            yield return null;
            yield return null;
            yield return null;
            PlayerInputReader.ClaimPointer();
            Assert.IsFalse(PlayerInputReader.ApplyClaims(EverythingPressed()).AttackHeld, "a press nobody saw begin went to the game although the UI has the pointer");
        }

        [UnityTest]
        public IEnumerator TheCoopPanel_ClaimsTheKeyboardForItsTextFields_AndThePointerUnderTheCursor()
        {
            yield return null;
            SandboxNetwork.ClaimInput(textFieldHasFocus: false, cursorOverPanel: false);
            Assert.IsFalse(PlayerInputReader.KeyboardClaimed);
            Assert.IsFalse(PlayerInputReader.PointerClaimed);

            SandboxNetwork.ClaimInput(textFieldHasFocus: true, cursorOverPanel: false);
            Assert.IsTrue(PlayerInputReader.KeyboardClaimed, "typing in the panel is not claimed");
            Assert.IsFalse(PlayerInputReader.PointerClaimed);
            var f = PlayerInputReader.ApplyClaims(EverythingPressed());
            AssertKeyboardNeutral(f, "typing an address");
            Assert.IsTrue(f.AttackHeld, "a click in the world while a text field has the focus");

            PlayerInputReader.ReleaseClaims();
            yield return null;
            SandboxNetwork.ClaimInput(textFieldHasFocus: false, cursorOverPanel: true);
            Assert.IsFalse(PlayerInputReader.KeyboardClaimed);
            Assert.IsTrue(PlayerInputReader.PointerClaimed, "a click on the panel is not claimed");
            f = PlayerInputReader.ApplyClaims(EverythingPressed());
            AssertKeyboardPassed(f, "cursor over the panel");
            Assert.IsFalse(f.AttackHeld, "clicking Host is a sword blow");

            // The panel sits in the top left corner and nowhere else.
            Assert.IsTrue(SandboxNetwork.PanelRect.Contains(new Vector2(20f, 20f)));
            Assert.IsFalse(SandboxNetwork.PanelRect.Contains(new Vector2(400f, 300f)));
        }
    }
}
