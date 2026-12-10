using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Claudeborgen.Tests
{
    // The idea chat's "Claude's turn" text tells a queued message apart from one Claude is working on.
    [TestClass]
    public class ClaudeTextTest
    {
        [TestMethod]
        public void Typing_QueuedAndWorking_AreTold_Apart()
        {
            Assert.AreEqual("Väntar på Claude…", ClaudeText.Typing(ConversationState.WaitingForClaude));
            Assert.AreEqual("Claude tänker…", ClaudeText.Typing(ConversationState.ClaudeWorking));
        }
    }
}
