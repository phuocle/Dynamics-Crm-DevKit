using System;
using System.IO;
using DynamicsCrm.DevKit.Tool.Commands;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DynamicsCrm.DevKit.Tool.UnitTests
{
    internal class DecryptCommandHarness : DecryptCommand
    {
        public bool ThrowInRunTask;
        public int Invoke(DecryptSettings settings) => Execute(CommandContextFactory.Create(), settings, default);
        internal override int RunTask(DecryptSettings settings) =>
            ThrowInRunTask ? throw new Exception("boom") : base.RunTask(settings);
    }

    internal class CreateEntityCommandHarness : CreateEntityCommand
    {
        public bool StubCore;
        public int Invoke(CreateEntitySettings settings) => Execute(CommandContextFactory.Create(), settings, default);
        internal override void RunTaskCore(CreateEntitySettings settings)
        {
            if (StubCore) return;
            base.RunTaskCore(settings);
        }
    }

    internal class SolutionLayerCommandHarness : SolutionLayerCommand
    {
        public bool StubCore;
        public int Invoke(SolutionLayerSettings settings) => Execute(CommandContextFactory.Create(), settings, default);
        internal override void RunTaskCore(SolutionLayerSettings settings)
        {
            if (StubCore) return;
            base.RunTaskCore(settings);
        }
    }

    [TestClass]
    public class CommandExecuteTests
    {
        private string tempDir;

        [TestInitialize]
        public void Setup()
        {
            tempDir = Path.Combine(Path.GetTempPath(), "devkit-tool-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
        }

        [TestCleanup]
        public void Cleanup()
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }

        [TestMethod]
        public void DecryptCommand_Success_Returns0()
        {
            var harness = new DecryptCommandHarness();
            Assert.AreEqual(0, harness.Invoke(new DecryptSettings { Password = "anything" }));
        }

        [TestMethod]
        public void DecryptCommand_RunTaskThrows_Returns1()
        {
            var harness = new DecryptCommandHarness { ThrowInRunTask = true };
            Assert.AreEqual(1, harness.Invoke(new DecryptSettings { Password = "anything" }));
        }

        [TestMethod]
        public void CreateEntityCommand_StubCore_Returns0()
        {
            var harness = new CreateEntityCommandHarness { StubCore = true };
            Assert.AreEqual(0, harness.Invoke(new CreateEntitySettings
            {
                Connection = "c", Solution = "s", EntityDisplayName = "e", EntityType = "UserOwned"
            }));
        }

        [TestMethod]
        public void CreateEntityCommand_BadConnection_Returns1()
        {
            var harness = new CreateEntityCommandHarness();
            Assert.AreEqual(1, harness.Invoke(new CreateEntitySettings
            {
                Connection = "bogus", Solution = "s", EntityDisplayName = "e", EntityType = "UserOwned"
            }));
        }

        [TestMethod]
        public void SolutionLayerCommand_StubCore_Returns0()
        {
            var harness = new SolutionLayerCommandHarness { StubCore = true };
            Assert.AreEqual(0, harness.Invoke(new SolutionLayerSettings { Connection = "c", Solutions = " a , b " }));
        }

        [TestMethod]
        public void SolutionLayerCommand_BadConnection_Returns1()
        {
            var harness = new SolutionLayerCommandHarness();
            Assert.AreEqual(1, harness.Invoke(new SolutionLayerSettings { Connection = "bogus", Solutions = "a" }));
        }
    }
}
