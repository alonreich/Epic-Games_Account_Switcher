using System;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    [TestClass]
    public class AgentRulesTests
    {
        private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(Repo.Root, Path.Combine(parts)));

        [TestMethod]
        public void Agent_rules_keep_the_private_data_rule_first()
        {
            var agents = Read("AGENTS.md");
            StringAssert.Contains(agents, @"..\Projects_Sensitive_Data\Epic-Games_Account_Switcher\");
            StringAssert.Contains(agents, "Notes about anything that is not part of this repository");
            StringAssert.DoesNotMatch(agents, new Regex(@"[A-Za-z]:\\[A-Za-z]"));
            var rule = agents.IndexOf("PRIVATE DATA RULE", StringComparison.Ordinal);
            Assert.IsTrue(rule >= 0 && rule < agents.IndexOf("## Every task", StringComparison.Ordinal), "The private-data rule must come first.");
        }

        [TestMethod]
        public void Claude_and_Gemini_read_the_same_rules()
        {
            Assert.AreEqual("@AGENTS.md", Read("CLAUDE.md").Trim());
            Assert.AreEqual("@AGENTS.md", Read("GEMINI.md").Trim());
        }

        [TestMethod]
        public void Every_commit_and_push_runs_the_shared_leak_check()
        {
            StringAssert.Contains(Read("developer_tools", "Sanitize_Check.cmd"), "ai-sanitize.exe");
            StringAssert.Contains(Read(".github", "workflows", "leak-check.yml"), "ai-sanitize.exe");
        }
    }
}
