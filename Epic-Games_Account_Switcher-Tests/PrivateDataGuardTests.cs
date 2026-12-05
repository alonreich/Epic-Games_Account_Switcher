using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    /// <summary>
    /// The private-data guard (developer_tools\Guard-PrivateData.ps1) that the git hooks run before every commit and push:
    /// it finds private values, masks them in its output, refuses to scan the vault, and the hooks, CI and agent
    /// instructions keep calling it. Runs on a temporary git repository with a temporary vault and INVENTED values only:
    /// real private values never go into this repository.
    /// </summary>
    [TestClass]
    public class PrivateDataGuardTests
    {
        // Invented: not a real name, e-mail or id of anybody.
        private const string Term = "Zorblax-Quintar77";
        private const string NoRefs = "0000000000000000000000000000000000000000";

        private string _root, _repo, _vault;

        [TestInitialize]
        public void Setup()
        {
            _root = Path.Combine(Path.GetTempPath(), "egas_guard_" + Guid.NewGuid().ToString("N"));
            _repo = Path.Combine(_root, "repo");
            _vault = Path.Combine(_root, "vault");
            Directory.CreateDirectory(_repo);
            Directory.CreateDirectory(_vault);
            File.WriteAllText(Path.Combine(_vault, "private-terms.txt"), "# test vault\r\n" + Term + "\r\n");
            Git("init", "-q");
            Git("config", "user.name", "Test Bot");
            Git("config", "user.email", "bot@example.com");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", "no-hooks");
        }

        [TestCleanup]
        public void Cleanup()
        {
            try
            {
                // git marks object files read-only.
                foreach (var f in Directory.GetFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(_root, true);
            }
            catch { }
        }

        private static (int code, string output) Run(string file, string args, string cwd, string vault = null, string stdin = "", (string name, string value)[] env = null)
        {
            var psi = new ProcessStartInfo(file, args)
            {
                WorkingDirectory = cwd,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            if (vault != null) psi.Environment["EGAS_SENSITIVE_DIR"] = vault;
            psi.Environment.Remove("EGAS_SANITIZER");
            foreach (var (name, value) in env ?? []) psi.Environment[name] = value;
            using var p = Process.Start(psi)!;
            p.StandardInput.Write(stdin);
            p.StandardInput.Close();   // never leave the guard waiting for input
            var err = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(120_000)) { try { p.Kill(true); } catch { } Assert.Fail(file + " " + args + " did not finish."); }
            return (p.ExitCode, output + err.Result);
        }

        private string Git(params string[] args)
        {
            var quoted = string.Join(" ", Array.ConvertAll(args, a => a.Contains(' ') ? "\"" + a + "\"" : a));
            var (code, output) = Run("git", quoted, _repo);
            Assert.AreEqual(0, code, "git " + quoted + ": " + output);
            return output.Trim();
        }

        private (int code, string output) Guard(string args, string stdin = "", string vault = null, (string, string)[] env = null)
        {
            var script = Path.Combine(Repo.Root, "developer_tools", "Guard-PrivateData.ps1");
            return Run("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" " + args, _repo, vault ?? _vault, stdin, env);
        }

        [TestMethod]
        public void On_CI_the_build_machine_user_and_name_are_not_private()
        {
            // CI's user (also a public allow-list placeholder) must not block the CI check itself.
            Stage("allow.txt", "userpath: runneradmin\r\nhost: fv-az123-456\r\n");
            var ci = new[] { ("GITHUB_ACTIONS", "true"), ("USERNAME", "runneradmin"), ("COMPUTERNAME", "fv-az123-456") };
            var (code, output) = Guard("-Mode Staged -NoSanitizer", env: ci);
            Assert.AreEqual(0, code, output);
            // Off CI the same names count as private.
            var local = new[] { ("GITHUB_ACTIONS", ""), ("USERNAME", "runneradmin"), ("COMPUTERNAME", "fv-az123-456") };
            Assert.AreEqual(1, Guard("-Mode Staged -NoSanitizer", env: local).code);
        }

        private void Stage(string name, string text)
        {
            File.WriteAllText(Path.Combine(_repo, name), text);
            Git("add", name);
        }

        [TestMethod]
        public void Staged_private_value_blocks_and_is_masked()
        {
            // Another spelling of the private value (separator and case) is found too.
            Stage("notes.txt", "line one\r\nowner: zorblax_quintar77 (main account)\r\n");
            var (code, output) = Guard("-Mode Staged -NoSanitizer");
            Assert.AreEqual(1, code, output);
            StringAssert.Contains(output, "FOUND | private | vault private-terms.txt | at=notes.txt:2");
            Assert.IsFalse(output.Contains("orblax", StringComparison.OrdinalIgnoreCase), "The private value must be masked in the output: " + output);
            StringAssert.Contains(output, "BLOCKED");
        }

        [TestMethod]
        public void Staged_clean_files_pass()
        {
            Stage("readme.txt", "Placeholders are fine: user@example.com, C:\\Users\\Public\\Desktop.\r\n");
            var (code, output) = Guard("-Mode Staged -NoSanitizer");
            Assert.AreEqual(0, code, output);
            StringAssert.Contains(output, "findings=0 | clean");
        }

        [TestMethod]
        public void Staged_unknown_email_and_user_folder_block()
        {
            // Invented, and split in the source so that the guard does not report this test file itself.
            Stage("config.txt", "contact = jane.roe" + "@mailbox.zz\r\nlog = C:\\Users\\" + "SomeoneElse\\AppData\\Local\\app.log\r\n");
            var (code, output) = Guard("-Mode Staged -NoSanitizer");
            Assert.AreEqual(1, code, output);
            StringAssert.Contains(output, "FOUND | email | e-mail address | at=config.txt:1");
            StringAssert.Contains(output, "FOUND | user-path | Windows user folder in a path | at=config.txt:2");
        }

        [TestMethod]
        public void Staged_private_value_in_a_file_name_blocks()
        {
            Stage(Term + ".txt", "nothing private inside\r\n");
            var (code, output) = Guard("-Mode Staged -NoSanitizer");
            Assert.AreEqual(1, code, output);
            StringAssert.Contains(output, "at=staged file names");
        }

        [TestMethod]
        public void Commit_message_with_a_private_value_blocks()
        {
            var msg = Path.Combine(_root, "COMMIT_EDITMSG");
            File.WriteAllText(msg, "Fix the card of Zorblax Quintar77\r\n# git comment lines are ignored\r\n");
            Assert.AreEqual(1, Guard("-Mode CommitMsg -MessageFile \"" + msg + "\"").code);
            File.WriteAllText(msg, "Fix the card layout\r\n");
            Assert.AreEqual(0, Guard("-Mode CommitMsg -MessageFile \"" + msg + "\"").code);
        }

        [TestMethod]
        public void Push_finds_a_value_that_a_later_commit_removed()
        {
            Stage("a.txt", "owner " + Term + "\r\n");
            Git("commit", "-q", "-m", "add");
            Stage("a.txt", "owner removed\r\n");
            Git("commit", "-q", "-m", "remove");
            var head = Git("rev-parse", "HEAD");
            // What git gives pre-push on stdin: <local ref> <local sha> <remote ref> <remote sha> (a new branch here).
            var (code, output) = Guard("-Mode Push -NoSanitizer", "refs/heads/main " + head + " refs/heads/main " + NoRefs + "\n");
            Assert.AreEqual(1, code, output);
            StringAssert.Contains(output, "commits=2");
            StringAssert.Contains(output, "at=history ");
            Assert.IsFalse(output.Contains("orblax", StringComparison.OrdinalIgnoreCase), output);
        }

        [TestMethod]
        public void The_vault_is_never_scanned()
        {
            var (code, output) = Guard("-Mode All -NoSanitizer", vault: _repo);
            Assert.AreEqual(2, code, output);
            StringAssert.Contains(output, "private vault");
        }

        [TestMethod]
        public void Hooks_CI_and_agent_instructions_keep_the_guard()
        {
            string Read(params string[] parts) => File.ReadAllText(Path.Combine(Repo.Root, Path.Combine(parts)));
            var preCommit = Read(".githooks", "pre-commit");
            var prePush = Read(".githooks", "pre-push");
            // The commands themselves (the comments above them mention both scripts too).
            int At(string text, string command) => text.IndexOf("-File developer_tools/" + command, StringComparison.Ordinal);
            var guardCommit = At(preCommit, "Guard-PrivateData.ps1 -Mode Staged || exit 1");
            Assert.IsTrue(guardCommit >= 0 && guardCommit < At(preCommit, "Run-Checks.ps1 -Fast"), "pre-commit must run the guard first and stop when it fails.");
            Assert.IsTrue(At(Read(".githooks", "commit-msg"), "Guard-PrivateData.ps1 -Mode CommitMsg -MessageFile \"$1\"") >= 0, "commit-msg must run the guard.");
            var guardPush = At(prePush, "Guard-PrivateData.ps1 -Mode Push || exit 1");
            Assert.IsTrue(guardPush >= 0 && guardPush < At(prePush, "Run-Checks.ps1"), "pre-push must run the guard first and stop when it fails.");
            StringAssert.Contains(Read(".github", "workflows", "build.yml"), "Guard-PrivateData.ps1 -Mode All");

            // The same mandatory rule at the top of every agent file.
            var claude = Read("CLAUDE.md");
            Assert.AreEqual(claude, Read("AGENTS.md"), "AGENTS.md must stay identical to CLAUDE.md.");
            Assert.AreEqual(claude, Read("GEMINI.md"), "GEMINI.md must stay identical to CLAUDE.md.");
            StringAssert.Contains(claude, @"..\Projects_Sensitive_Data\Epic-Games_Account_Switcher\");
            StringAssert.Contains(claude, @"..\Sanitization\Compiled\ai-sanitize.exe");
            // No path of the machine in the public agent files (it lives in the vault).
            StringAssert.DoesNotMatch(claude, new System.Text.RegularExpressions.Regex(@"[A-Za-z]:\\[A-Za-z]"));
            StringAssert.Contains(claude, "Guard-PrivateData.ps1");
            var rule = claude.IndexOf("PRIVATE DATA RULE", StringComparison.Ordinal);
            Assert.IsTrue(rule >= 0 && rule < claude.IndexOf("1. Before ANY work", StringComparison.Ordinal), "The private-data rule must come first.");
            StringAssert.Contains(claude, "Notes about anything that is not part of this repository");
        }
    }
}
