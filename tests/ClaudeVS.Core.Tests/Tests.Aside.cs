using System;
using System.Linq;
using ClaudeVS.Core.Chat;
using ClaudeVS.Core.Cli;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Tests
{
    /// <summary>Phase 143: a question on the side.</summary>
    internal static partial class Program
    {
        private static SideAnswer Aside(string text, bool synthetic = false) => SideAnswer.Parse(new JObject { ["response"] = text, ["synthetic"] = synthetic });

        private static void Test_Aside_Typed()
        {
            Eq("which file was it?", SlashCommands.Argument("/btw which file was it?", "btw"));
            Eq("two\nlines", SlashCommands.Argument("  /BTW\ntwo\nlines\n", "btw"), "space in front, a line break after it, any case");
            Eq("", SlashCommands.Argument("/btw ", "btw"), "nothing asked");
            Eq(null, SlashCommands.Argument("/btwx y", "btw"), "another command");
            Eq(null, SlashCommands.Argument("see /btw", "btw"));
            Eq(null, SlashCommands.Argument("", "btw"));
            True(SlashCommands.Match(SlashCommands.BuiltIn, "/bt").Any(c => c.Name == "btw"), "offered while typing");
        }

        private static void Test_Aside_FollowUp()
        {
            var asides = new SideExchange();
            True(asides.Request("a")["history"] == null, "the first one has nothing before it");
            asides.Add("a", Aside(" one \n"));
            asides.Add("b", Aside("can't answer now", synthetic: true));
            asides.Add("c", null);
            Eq("[{\"question\":\"a\",\"response\":\"one\"}]", asides.Request("d")["history"].ToString(Newtonsoft.Json.Formatting.None), "only what the model answered");
            for (int i = 0; i < 12; i++) asides.Add("q" + i, Aside("r" + i));
            var history = (JArray)asides.Request("last")["history"];
            Eq(SideExchange.MaxHistory, history.Count);
            Eq("q2", (string)history[0]["question"], "the latest ones");
            asides.Clear();
            True(asides.Request("a")["history"] == null, "closed: afresh");
            Eq(null, Aside("  "), "an empty answer is none");
            Eq(null, SideAnswer.Parse(null));
        }

        private static void Test_Aside_Session()
        {
            string first = null, second = null;
            FakeClaude.Talk("ok", new ClaudeLaunchOptions { Model = ModelChoice.Haiku }, 1, (s, i) =>
            {
                var asides = new SideExchange();
                var a = s.AskAsideAsync(asides.Request("one")).GetAwaiter().GetResult(); // before the first message: starts the process
                first = a?.Text;
                asides.Add("one", a);
                second = s.AskAsideAsync(asides.Request("two")).GetAwaiter().GetResult()?.Text;
            });
            Eq("one after 0", first);
            Eq("two after 1", second);
        }
    }
}
