using NUnit.Framework;
using Phazeless.Dungeon;

namespace Phazeless.Tests
{
    /// <summary>The run log's frame tally (RunLogTotals.Frames.cs): its numbers and its line in the summary.</summary>
    public class RunLogFramesTests
    {
        [Test]
        public void Tally_CountsFramesSpikesAndTheWorstPercent()
        {
            var t = new RunLogTotals.FrameTally();
            for (int i = 0; i < 990; i++) t.Add(1f / 240f, false, 0);
            for (int i = 0; i < 8; i++) t.Add(0.0083f, false, 0, missed: true);
            t.Add(0.03f, true, 1, missed: true);
            t.Add(0.2f, false, 0, missed: true);
            t.AddLoading(2f);
            Assert.AreEqual(1000, t.Count);
            Assert.AreEqual(10, t.Missed);
            Assert.AreEqual(2, t.Over25);
            Assert.AreEqual(1, t.Over50);
            Assert.AreEqual(1, t.HitStops);
            Assert.AreEqual(0.03f, t.HitStopSeconds, 1e-5f);
            Assert.AreEqual(0.2f, t.Worst, 1e-6f, "the loading frame is kept apart");
            Assert.AreEqual(2f, t.LoadingWorst, 1e-6f);
            // The longest 1 % (10 frames) reach 8.3 ms or more: the top of that quarter-millisecond bucket.
            Assert.AreEqual(0.0085f, t.WorstPercent, 0.00026f);
            Assert.That(t.Fps, Is.InRange(200f, 240f));
        }

        [Test]
        public void Summary_HasAFramesLinePerFloor()
        {
            var totals = new RunLogTotals();
            totals.Frames(1).Add(0.004f, false, 0);
            totals.Frames(2).Add(0.005f, false, 0);
            var text = totals.Text();
            StringAssert.Contains("Кадры (вне меню", text);
            StringAssert.Contains("\n  1 | 250 |", text);
            StringAssert.Contains("\n  2 | 200 |", text);
        }
    }
}
