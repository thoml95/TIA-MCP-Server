using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.TestSuite;
using Siemens.Engineering.TestSuite.StyleGuide;

namespace TiaOpennessMcp.Tia
{
    // Programming style guide checks of TIA Portal Test Suite (Openness Support > Functions for Style guide): rule sets
    // live in TestSuiteService.StyleGuideGroup; RuleSetExecutor.Run checks a rule set, a list of them or the whole folder
    // and returns TestResults with a message tree. The check reads the project; it does not change program code.
    public partial class TiaManager
    {
        private StyleGuideSystemGroup RequireStyleGuide()
        {
            EnsureProjectOpen();
            TestSuiteService? testSuite = null;
            try
            {
                testSuite = _project!.GetService<TestSuiteService>();
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                throw new InvalidOperationException("TIA Portal Test Suite is not available: " + ex.Message, ex);
            }
            return testSuite?.StyleGuideGroup
                ?? throw new InvalidOperationException("TIA Portal Test Suite (Style guide) is not available in this project. It needs the Test Suite option package and license.");
        }

        public StyleGuideRuleSetList ListStyleGuideRuleSets()
        {
            StyleGuideSystemGroup group = RequireStyleGuide();
            return new StyleGuideRuleSetList { RuleSets = group.RuleSets.Select(r => r.Name).ToList() };
        }

        public StyleGuideImportResult LoadStyleGuideRuleSets(string filePath, bool overwrite)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException($"Rule set file not found: '{filePath}'");
            StyleGuideSystemGroup group = RequireStyleGuide();
            IList<RuleSet> loaded = group.RuleSets.LoadFromFile(new FileInfo(filePath),
                overwrite ? ImportOptions.Override : ImportOptions.None, RSLoadOptions.None);
            return new StyleGuideImportResult { Loaded = loaded.Select(r => r.Name).ToList() };
        }

        public StyleGuideRunResult RunStyleGuide(IList<string> ruleSetNames, int maxMessages, bool onlyProblems)
        {
            StyleGuideSystemGroup group = RequireStyleGuide();
            var sets = new List<RuleSet>();
            foreach (string name in ruleSetNames)
                sets.Add(group.RuleSets.Find(name.Trim())
                    ?? throw new ArgumentException($"Rule set '{name}' was not found. Available: {string.Join(", ", group.RuleSets.Select(r => r.Name))}."));
            if (group.RuleSets.Count == 0)
                throw new InvalidOperationException("The project has no style guide rule sets. Create one in the Test Suite or load one with tia_styleguide_load_rule_sets.");

            RuleSetExecutor executor = (sets.Count > 0 ? sets[0].GetService<RuleSetExecutor>() : group.GetService<RuleSetExecutor>())
                ?? throw new InvalidOperationException("The style guide executor (RuleSetExecutor) is not available.");
            TestResults results = sets.Count == 0
                ? executor.Run(group)
                : sets.Count == 1 ? executor.Run(sets[0]) : executor.Run(sets);

            var result = new StyleGuideRunResult
            {
                RuleSets = sets.Count == 0 ? group.RuleSets.Select(r => r.Name).ToList() : sets.Select(s => s.Name).ToList(),
                State = results.State.ToString(),
                Errors = results.ErrorCount,
                Warnings = results.WarningCount
            };
            int total = 0;
            void Walk(TestResultsMessageComposition messages, int depth)
            {
                foreach (TestResultsMessage m in messages)
                {
                    total++;
                    bool problem = m.State == TestResultsState.Error || m.State == TestResultsState.Warning || m.ErrorCount > 0 || m.WarningCount > 0;
                    if ((!onlyProblems || problem) && result.Messages.Count < maxMessages)
                        result.Messages.Add(new StyleGuideMessage
                        {
                            Depth = depth,
                            State = m.State.ToString(),
                            Path = SafeString(() => m.Path),
                            Description = SafeString(() => m.Description),
                            Errors = m.ErrorCount,
                            Warnings = m.WarningCount
                        });
                    Walk(m.Messages, depth + 1);
                }
            }
            Walk(results.Messages, 0);
            result.TotalMessages = total;
            if (result.Messages.Count >= maxMessages)
                result.Notes.Add($"Message list cut at max_messages ({maxMessages}).");
            return result;
        }
    }

    public class StyleGuideRuleSetList
    {
        public List<string> RuleSets { get; set; } = new List<string>();
    }

    public class StyleGuideImportResult
    {
        public List<string> Loaded { get; set; } = new List<string>();
    }

    public class StyleGuideMessage
    {
        public int Depth { get; set; }
        public string State { get; set; } = "";
        public string Path { get; set; } = "";
        public string Description { get; set; } = "";
        public int Errors { get; set; }
        public int Warnings { get; set; }
    }

    public class StyleGuideRunResult
    {
        public List<string> RuleSets { get; set; } = new List<string>();
        public string State { get; set; } = "";
        public int Errors { get; set; }
        public int Warnings { get; set; }
        public int TotalMessages { get; set; }
        public List<StyleGuideMessage> Messages { get; set; } = new List<StyleGuideMessage>();
        public List<string> Notes { get; set; } = new List<string>();
    }
}
