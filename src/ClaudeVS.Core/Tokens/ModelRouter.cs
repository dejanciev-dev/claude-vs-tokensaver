using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ClaudeVS.Core.Cli;

namespace ClaudeVS.Core.Tokens
{
    /// <summary>The line under a routed prompt and its tooltip.</summary>
    public static class RouteText
    {
        /// <summary>
        /// "Auto → Sonnet, low effort" when both were on Auto; "Auto → Sonnet" or "Auto → low effort" when only one
        /// was (the other is what you picked, shown in the footer).
        /// </summary>
        public static string Note(bool modelAuto, bool effortAuto, ModelChoice model, EffortChoice effort)
        {
            var parts = new List<string>();
            string m = model.ToCli();
            if (modelAuto && m != null) parts.Add(char.ToUpperInvariant(m[0]) + m.Substring(1));
            string e = effort.ToCli();
            if (effortAuto && e != null) parts.Add((e == "xhigh" ? "extra high" : e) + " effort");
            return parts.Count == 0 ? null : "Auto → " + string.Join(", ", parts);
        }

        /// <summary>
        /// While Claude works a prompt isn't routed (Phase 140): it may join the running turn, and a switch would move the
        /// rest of that turn to the other model and write its cache again. Null when nothing is on Auto.
        /// </summary>
        public static string WhileWorking(bool modelAuto, bool effortAuto, ModelChoice running)
        {
            if (!modelAuto && !effortAuto) return null;
            string m = modelAuto ? running.ToCli() : null;
            return "Auto → stays on " + (m != null ? char.ToUpperInvariant(m[0]) + m.Substring(1) : modelAuto ? "the running turn's model" : "the running turn's effort");
        }

        /// <summary>"Picked by the Haiku router: asks for an explanation, no code changes" (the reason without its prefix).</summary>
        public static string Tip(bool byHaiku, string reason)
        {
            reason = (reason ?? "").Trim();
            if (reason.StartsWith("Haiku router", StringComparison.Ordinal)) reason = reason.Substring("Haiku router".Length).TrimStart(':', ' ');
            if (reason == "default") reason = "";
            string who = byHaiku ? "Picked by the Haiku router" : "Picked by the local router";
            return reason.Length == 0 ? who : who + ": " + reason;
        }
    }

    public sealed class RouteRequest
    {
        public string Prompt { get; set; } = "";
        /// <summary>Lines of code attached to the prompt (selection snippet etc.).</summary>
        public int AttachedCodeLines { get; set; }
        public int AttachedFiles { get; set; }
        /// <summary>The model this conversation's last prompt went to, routed or picked (Auto = none yet).</summary>
        public ModelChoice CurrentModel { get; set; } = ModelChoice.Auto;
        public EffortChoice CurrentEffort { get; set; } = EffortChoice.Auto;
        /// <summary>The model or effort picked by hand, which the decision keeps (Phase 148); Auto = the router's to choose.</summary>
        public ModelChoice PickedModel { get; set; } = ModelChoice.Auto;
        public EffortChoice PickedEffort { get; set; } = EffortChoice.Auto;
        /// <summary>Claude Code applies no higher effort (<c>maxEffortLevel</c>, or an organization's cap); null when none.</summary>
        public EffortChoice? EffortCap { get; set; }
        /// <summary>Current context fill: what a model without a warm cache has to write again.</summary>
        public long ContextTokens { get; set; }
        /// <summary>What each model has cached of it; null: all of it on <see cref="CurrentModel"/>, just now, for 5 minutes.</summary>
        public ModelCaches Caches { get; set; }
        /// <summary>The prices to compare with; null = the defaults.</summary>
        public PriceTable Prices { get; set; }
        /// <summary>When the prompt is sent; null = now.</summary>
        public DateTime? NowUtc { get; set; }
        /// <summary>The ID an alias resolves to ("haiku" → "claude-haiku-5-5"), or null: its price and cache are that model's.</summary>
        public Func<string, string> ResolveId { get; set; }
        /// <summary>A few lines on the conversation for the Haiku router (<see cref="HaikuRouter.Summary"/>); null when there is none yet. The local rules don't read it.</summary>
        public string Conversation { get; set; }
        /// <summary>Extended thinking is off: another effort then costs the cache.</summary>
        public bool ThinkingOff { get; set; }
        /// <summary>
        /// The chat is in plan mode. Claude Code answers the alias "haiku" with Sonnet there, but the session asks for
        /// Haiku by its full ID (Phase 67), so routing doesn't change; kept for the Haiku router's request and the log.
        /// </summary>
        public bool PlanMode { get; set; }
    }

    public sealed class RouteDecision
    {
        public ModelChoice Model { get; set; }
        public EffortChoice Effort { get; set; }
        public double Score { get; set; }
        public string Reason { get; set; }
        /// <summary>The prompt says plainly that it is hard, or that the last answer failed: a dearer model may be taken in a large conversation.</summary>
        public bool ClearlyHard { get; set; }
        /// <summary>The prompt goes with the last one ("yes, go ahead"), or says it failed: decided by that, not by its own words.</summary>
        public bool FromLast { get; set; }
        /// <summary>
        /// The words say little, or two things at once: no keyword, simple ones beside others, or a single hard one. Only then is the
        /// Haiku router asked, when it is on.
        /// </summary>
        public bool Unsure { get; set; }
        public override string ToString() => $"{Model.ToCli()}/{Effort.ToCli()} (score {Score:0.0}): {Reason}";
    }

    /// <summary>
    /// Cheap, local, deterministic prompt classifier. No API call — spending tokens to save tokens
    /// rarely pays off for routing. Picks the smallest model/effort likely to do the job.
    ///
    /// Cache awareness: the prompt cache is per model, so on another one the conversation is written to the cache again
    /// (1.25x input, 2x for a 1-hour cache). <see cref="WeighCosts"/> compares what the prompt costs either way.
    /// </summary>
    public sealed class ModelRouter
    {


        // Keywords match whole words (plus common endings: -s, -es, -ed, -d, -ing, -er).
        // A trailing '*' marks a stem that may be followed by any letters ("optimi*" → optimize, optimization).
        private static readonly Regex[] Hard = Keywords(
            "architect*", "design pattern", "redesign*", "refactor*", "migrat*", "rewrit*",
            "race condition*", "deadlock*", "thread-safe", "thread safe", "concurren*", "memory leak*", "performance",
            "optimi*", "root cause", "investigat*", "why does", "why is", "security", "vulnerab*", "algorithm",
            "across the solution", "whole solution", "entire solution", "all projects", "end-to-end", "plan",
            // Macedonian, in Cyrillic and in Latin letters (Phase 148)
            "архитектур*", "рефактор*", "редизајн*", "мигрира*", "миграци*", "препиш*", "оптимиз*", "перформанс*", "безбедност*", "ранлив*", "истраж*", "зошто", "алгоритам*", "алгоритм*", "цело решение", "целото решение", "сите проекти", "план", "планирај",
            "arhitektur*", "refaktor*", "redizajn*", "migrira*", "prepis*", "performans*", "bezbednost*", "istraz*", "zosto", "zoshto", "algoritam*", "algoritm*", "celoto resenie", "celoto reshenie", "site proekti", "planiraj");

        private static readonly Regex[] Medium = Keywords(
            "implement*", "add", "updat*", "extend*", "chang*", "modif*", "improv*", "enhanc*",
            "creat*", "write test", "unit test", "fix", "bug", "endpoint", "controller",
            "component", "service", "repositor*", "query", "stored procedure", "migration script", "error", "exception",
            "додад*", "додај*", "додава*", "имплемент*", "промени*", "промена", "измени*", "измена", "смени*", "подобр*", "направи*", "креира*", "напиши*", "поправ*", "ажурира*", "грешк*", "тест", "тестови", "сервис*", "компонент*",
            "dodad*", "dodaj*", "promeni*", "izmeni*", "smeni*", "podobri*", "napravi*", "kreira*", "napisi*", "napishi*", "popravi*", "azurira*", "greska*", "greshka*", "testovi", "servis*", "komponent*");

        private static readonly Regex[] Easy = Keywords(
            "renam*", "typo", "format*", "comment", "docstring", "xml doc", "summar*", "explain this", "what does",
            "what is", "translat*", "convert this", "regex", "spelling", "sort the", "reorder", "one-liner", "simple",
            "commit message", "add using", "remove unused",
            "преимену*", "правопис*", "коментар*", "објасни*", "што прави", "што е", "што враќа", "преведи*", "резимира*", "сумира*", "форматира*", "едноставн*",
            "preimenu*", "pravopis*", "komentar*", "objasni*", "sto pravi", "shto pravi", "sto e", "shto e", "sto vraka", "shto vrakja", "prevedi*", "ednostavn*");

        private static Regex[] Keywords(params string[] words) => words.Select(w =>
        {
            bool stem = w.EndsWith("*");
            string core = Regex.Escape(stem ? w.Substring(0, w.Length - 1) : w);
            string pattern = @"(?<![\w-])" + core + (stem ? @"[\w-]*" : @"(?:s|es|ed|d|ing|er)?(?![\w-])");
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        }).ToArray();

        private static readonly Regex FilePath = new Regex(@"[\w\-./\\]+\.(cs|ts|tsx|js|html|scss|css|sql|json|xml|csproj|razor|cshtml|xaml|py|md)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>The highest effort the router picks; the ones above are only ever your own pick.</summary>
        private const EffortChoice TopEffort = EffortChoice.High;

        public RouteDecision Route(RouteRequest r)
        {
            var d = ByWords(r);
            if (r.CurrentModel != ModelChoice.Auto)
            {
                var lastEffort = r.CurrentEffort == EffortChoice.Auto ? EffortChoice.Medium : r.CurrentEffort;
                if (PromptCue.IsFailedAttempt(r.Prompt)) d = StepUp(d, r, lastEffort);
                else if (PromptCue.IsFollowUp(r.Prompt))
                {
                    // Fable is never the router's pick, not even to go on with: the next one down
                    var model = r.CurrentModel == ModelChoice.Fable ? ModelChoice.Opus : r.CurrentModel;
                    d = new RouteDecision { Model = model, Effort = lastEffort, Score = d.Score, Reason = "goes on from the last prompt", FromLast = true };
                }
            }
            return KeepPicked(WeighCosts(d, r), r);
        }

        /// <summary>What you picked by hand stays, and no effort goes above the cap.</summary>
        public static RouteDecision KeepPicked(RouteDecision d, RouteRequest r)
        {
            if (d == null || r == null) return d;
            d.Effort = ClaudeSettings.Cap(d.Effort, r.EffortCap);
            if (r.PickedModel != ModelChoice.Auto) d.Model = r.PickedModel;
            if (r.PickedEffort != EffortChoice.Auto) d.Effort = r.PickedEffort;
            return d;
        }

        /// <summary>
        /// The last answer didn't do it: one step up from what it ran on, the effort first (to <see cref="TopEffort"/> or the cap), then
        /// the model. No less than the prompt's own words ask for ("still deadlocks, find the root cause").
        /// </summary>
        private static RouteDecision StepUp(RouteDecision words, RouteRequest r, EffortChoice lastEffort)
        {
            var model = r.CurrentModel;
            var effort = lastEffort;
            bool effortFree = r.PickedEffort == EffortChoice.Auto && effort < ClaudeSettings.Cap(TopEffort, r.EffortCap);
            if (effortFree) effort++;
            else if (r.PickedModel == ModelChoice.Auto && Rank(model) < Rank(ModelChoice.Opus)) model++;
            if (words.Model == ModelChoice.Opus && r.PickedModel == ModelChoice.Auto && Rank(model) < Rank(ModelChoice.Opus)) { model = ModelChoice.Opus; effort = words.Effort; }
            else if (words.Model == ModelChoice.Opus && words.Effort > effort) effort = words.Effort;
            bool moved = model != r.CurrentModel || effort != lastEffort;
            return new RouteDecision
            {
                Model = model, Effort = effort, Score = words.Score, ClearlyHard = true, FromLast = true,
                Reason = $"the last answer ({r.CurrentModel.ToCli()}/{lastEffort.ToCli()}) didn't do it" + (moved ? "" : ", nothing higher to go to"),
            };
        }

        /// <summary>The model and effort the prompt's own words, length and attachments ask for.</summary>
        private static RouteDecision ByWords(RouteRequest r)
        {
            string p = (r.Prompt ?? "").ToLowerInvariant();
            var reasons = new List<string>();
            double score = 0;

            int hard = Hard.Count(k => k.IsMatch(p));
            int med = Medium.Count(k => k.IsMatch(p));
            int easy = Easy.Count(k => k.IsMatch(p));
            if (hard > 0) { score += Math.Min(hard, 3) * 2.5; reasons.Add($"{hard} hard keyword(s)"); }
            if (med > 0) { score += Math.Min(med, 3) * 0.75; reasons.Add($"{med} task keyword(s)"); }
            if (easy > 0) { score -= Math.Min(easy, 2) * 2.0; reasons.Add($"{easy} simple-task keyword(s)"); }

            int len = p.Length;
            if (len > 1500) { score += 2; reasons.Add("long prompt"); }
            else if (len > 500) { score += 1; }
            // Short is only a sign of an easy task when it asks for no change: "add more samples and update the
            // existing ones" is short but means writing code in several files.
            else if (len < 80 && hard == 0 && med == 0) { score -= 1; reasons.Add("short prompt"); }

            int files = FilePath.Matches(r.Prompt ?? "").Count + r.AttachedFiles;
            if (files >= 4) { score += 2; reasons.Add($"{files} files"); }
            else if (files >= 2) { score += 1; }

            if (r.AttachedCodeLines > 300) { score += 1.5; reasons.Add("large code attachment"); }
            else if (r.AttachedCodeLines > 0 && r.AttachedCodeLines <= 30 && hard == 0) { score -= 0.5; }

            ModelChoice model; EffortChoice effort;
            // Haiku, and low effort, only on a sign that the task is simple: without one, a short prompt can be hard work (Phase 148)
            if (score <= -1.5 && easy > 0) { model = ModelChoice.Haiku; effort = EffortChoice.Low; }
            else if (score < 3.5) { model = ModelChoice.Sonnet; effort = score < 1 && easy > 0 ? EffortChoice.Low : EffortChoice.Medium; }
            else if (score < 6) { model = ModelChoice.Opus; effort = EffortChoice.Medium; }
            else { model = ModelChoice.Opus; effort = EffortChoice.High; }

            return new RouteDecision
            {
                Model = model,
                Effort = effort,
                Score = score,
                ClearlyHard = score >= 6,
                Unsure = hard + med + easy == 0 || easy > 0 && hard + med > 0 || hard == 1,
                Reason = reasons.Count == 0 ? "default" : string.Join(", ", reasons),
            };
        }

        /// <summary>
        /// What the conversation's caches change in a decision (Phase 148), for the local rules and the Haiku router's answers alike. To a lesser model:
        /// the cheapest of it, the current one and any other with a warm cache, none of them less able than the one decided.
        /// To a dearer one: taken for a clearly hard prompt, or when caching the conversation for it costs less than
        /// <see cref="RouteCost.UpgradeLimitUsd"/>; else the current one works harder. An expired cache speaks for no model.
        /// </summary>
        public static RouteDecision WeighCosts(RouteDecision d, RouteRequest r)
        {
            if (d == null || r == null || r.CurrentModel == ModelChoice.Auto || r.ContextTokens <= 0) return d;
            var current = r.CurrentModel;
            var cost = new RouteCost(r);
            if (r.PickedModel != ModelChoice.Auto) { d.Model = r.PickedModel; return KeepEffort(d, r, cost); }
            if (d.Model == current) return KeepEffort(d, r, cost);

            // Fable is never the router's own pick; it stays only where leaving it is dear
            if (current == ModelChoice.Fable && cost.Rebuild(d.Model) < RouteCost.UpgradeLimitUsd) return d;

            var others = new[] { ModelChoice.Haiku, ModelChoice.Sonnet, ModelChoice.Opus }
                .Where(m => m != current && m != d.Model && Rank(m) > Rank(d.Model) && cost.Warm(m) > 0);
            if (Rank(d.Model) > Rank(current))
            {
                if (d.ClearlyHard || cost.Warm(current) == 0) return d;
                var able = new[] { d.Model }.Concat(others).Where(m => cost.Rebuild(m) < RouteCost.UpgradeLimitUsd).OrderBy(m => cost.Turn(m, d.Effort)).ToList();
                if (able.Count > 0) return Take(d, able[0], $"back on {able[0].ToCli()}, which still has the conversation cached");
                string dearer = d.Model.ToCli();
                var top = ClaudeSettings.Cap(TopEffort, r.EffortCap);
                var more = d.Effort < top ? d.Effort + 1 : top;
                bool raises = r.PickedEffort == EffortChoice.Auto && (r.CurrentEffort == EffortChoice.Auto || more > r.CurrentEffort);
                Take(d, current, $"kept {current.ToCli()} to reuse the prompt cache ({TokenMeter.Format(r.ContextTokens)} context)");
                if (raises) { d.Effort = more; d = KeepEffort(d, r, cost); if (d.Effort == more) d.Reason += $", at more effort instead of {dearer}"; }
                else if (r.PickedEffort == EffortChoice.Auto) d.Effort = r.CurrentEffort;
                return d;
            }

            double stay = cost.Turn(current, d.Effort), back = cost.WayBack();
            var cheapest = new[] { d.Model }.Concat(others).OrderBy(m => cost.Turn(m, d.Effort)).First();
            if (cost.Turn(cheapest, d.Effort) + back < stay) return Take(d, cheapest, $"back on {cheapest.ToCli()}, which still has the conversation cached");
            bool warm = cost.Warm(current) > 0;
            Take(d, current, warm ? $"kept {current.ToCli()} to reuse the prompt cache ({TokenMeter.Format(r.ContextTokens)} context)" : $"kept {current.ToCli()}, cheaper for this one ({TokenMeter.Format(r.ContextTokens)} context)");
            return KeepEffort(d, r, cost);
        }

        /// <summary>The model, with why when it isn't the one decided.</summary>
        private static RouteDecision Take(RouteDecision d, ModelChoice model, string why)
        {
            if (d.Model == model) return d;
            d.Model = model;
            d.Reason = (d.Reason == "default" ? "" : d.Reason + ", ") + why;
            return d;
        }

        /// <summary>
        /// On a model that loses its cache with another effort (before 5.5, or without thinking), the effort in use stays in a large warm
        /// conversation, unless the prompt is clearly hard.
        /// </summary>
        private static RouteDecision KeepEffort(RouteDecision d, RouteRequest r, RouteCost cost)
        {
            if (d.Model != r.CurrentModel || r.CurrentEffort == EffortChoice.Auto || d.Effort == r.CurrentEffort || d.ClearlyHard || r.PickedEffort != EffortChoice.Auto) return d;
            if (cost.Warm(d.Model) == 0 || cost.EffortKeepsCache(d.Model) || cost.RebuildAll(d.Model) < RouteCost.UpgradeLimitUsd) return d;
            d.Effort = r.CurrentEffort;
            d.Reason = (d.Reason == "default" ? "" : d.Reason + ", ") + $"kept {d.Effort.ToCli()} effort, as another would cost the prompt cache";
            return d;
        }

        private static int Rank(ModelChoice m) => m == ModelChoice.Haiku ? 1 : m == ModelChoice.Sonnet ? 2 : m == ModelChoice.Opus ? 3 : m == ModelChoice.Fable ? 4 : 0;
    }
}
