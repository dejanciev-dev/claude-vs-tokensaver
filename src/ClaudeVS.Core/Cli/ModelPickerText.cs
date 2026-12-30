using System.Globalization;
using ClaudeVS.Core.Tokens;

namespace ClaudeVS.Core.Cli
{
    /// <summary>What the model picker says for each choice: Claude Code's name for it and what it costs.</summary>
    public static class ModelPickerText
    {
        /// <summary>"Haiku 5.5" when Claude Code's models list names what the choice resolves to, else "Haiku"; Auto's own label.</summary>
        public static string Label(ModelChoice m, ModelCatalog models)
        {
            if (m == ModelChoice.Auto) return "Auto (route each prompt)";
            string id = models?.ResolvedId(m.ToCli());
            return (id != null ? models.DisplayName(id) : null) ?? m.ToString();
        }

        /// <summary>
        /// "$0.10 / $0.50 per Mtok in / out" from Options → Pricing, and for a model dearer than Opus "; 2× the Opus price;
        /// Auto never picks it". No price when the choice resolves to a model Options doesn't price and none was learned
        /// (<c>ANTHROPIC_DEFAULT_HAIKU_MODEL</c> pointing at an older one). Null for Auto.
        /// </summary>
        public static string Description(ModelChoice m, ModelCatalog models, PriceTable prices)
        {
            if (m == ModelChoice.Auto) return null;
            prices = prices ?? new PriceTable();
            string id = models?.ResolvedId(m.ToCli());
            ModelPrice p = id == null || PriceTable.IsCurrent(id) ? prices.For(m.ToCli()) : PriceTable.LearnedPrice(id);
            string price = p == null ? null : $"{Usd(p.Input)} / {Usd(p.Output)} per Mtok in / out";
            string dearer = prices.VersusOpus(m.ToCli()) is string v ? v + "; Auto never picks it" : null;
            return price != null && dearer != null ? price + "; " + dearer : price ?? dearer;
        }

        /// <summary>
        /// The model chip (Phase 148). On Auto what it last chose, and the effort applied: "Auto · Sonnet · Medium"; with only the effort on Auto
        /// "Sonnet · Auto · Medium"; both picked "Sonnet · High". A picked effort Claude Code doesn't apply shows both: "Opus · High → Medium (capped)".
        /// Before the first prompt: "Auto", "Sonnet".
        /// </summary>
        /// <param name="lastModel">The model the last prompt went to; Auto before any.</param>
        /// <param name="lastEffort">The effort it was sent with; Auto when none was.</param>
        /// <param name="applied">What Claude Code says it applies (<see cref="ClaudeSession.AppliedEffort"/>) for the model and effort picked; null when not known.</param>
        public static string Chip(ModelChoice model, EffortChoice effort, ModelChoice lastModel, EffortChoice lastEffort, string applied)
        {
            var parts = new System.Collections.Generic.List<string> { model.ToString() };
            if (model == ModelChoice.Auto && lastModel != ModelChoice.Auto) parts.Add(lastModel.ToString());
            var now = ClaudeSettings.Effort(applied);
            if (effort != EffortChoice.Auto)
                parts.Add(now == null || now == effort ? effort.ToString() : $"{effort} → {now}" + (now < effort ? " (capped)" : ""));
            else if (lastModel != ModelChoice.Auto && (now ?? lastEffort) is EffortChoice used && used != EffortChoice.Auto)
            {
                if (model != ModelChoice.Auto) parts.Add("Auto");
                parts.Add(used.ToString());
            }
            return string.Join(" · ", parts);
        }

        /// <summary>
        /// The model the next turn goes to, for the effort picker: the choice's resolved ID, or for Auto the model that
        /// answered last (null before any).
        /// </summary>
        public static string NextModel(ModelChoice m, ModelCatalog models, string lastModel) =>
            m == ModelChoice.Auto ? lastModel : models?.ResolvedId(m.ToCli()) ?? m.ToCli();

        /// <summary>
        /// For an effort level <paramref name="model"/> doesn't take: "Opus 4.6 takes no xhigh: Claude Code uses high",
        /// "Haiku 4.5 takes no effort: Claude Code drops it" (<see cref="ModelCatalog.EffortApplied"/>, probed with
        /// 2.1.328). Null when it takes it, for Auto, or when the catalog doesn't say.
        /// </summary>
        public static string EffortNote(EffortChoice effort, ModelCatalog models, string model)
        {
            string e = effort.ToCli();
            if (models == null || e == null || models.SupportsEffort(model, e) != false) return null;
            string name = models.DisplayName(model) ?? ModelCatalog.BareId(model);
            string applied = models.EffortApplied(model, e);
            return string.IsNullOrEmpty(applied) ? $"{name} takes no effort: Claude Code drops it" : $"{name} takes no {e}: Claude Code uses {applied}";
        }

        /// <summary>
        /// For a model that thinks whatever the Thinking switch says: "Sonnet 5.6 always thinks: a lower effort thinks less".
        /// <paramref name="model"/> null is Auto before any answer: said when none of the models it picks from can go
        /// without. Null when thinking can be turned off, or Claude Code doesn't say.
        /// </summary>
        public static string AlwaysThinks(ModelCatalog models, string model)
        {
            if (models == null) return null;
            if (model != null)
                return models.Find(model)?.CanTurnThinkingOff == false ? $"{models.DisplayName(model) ?? ModelCatalog.BareId(model)} always thinks: a lower effort thinks less" : null;
            foreach (var m in new[] { ModelChoice.Haiku, ModelChoice.Sonnet, ModelChoice.Opus })
                if (models.Find(m.ToCli())?.CanTurnThinkingOff != false) return null;
            return "The models Auto picks from always think: a lower effort thinks less";
        }

        /// <summary>"$0.10", "$4", "$2.50".</summary>
        public static string Usd(double v)
        {
            var c = CultureInfo.InvariantCulture;
            if (v < 1) return "$" + v.ToString("0.00##", c);
            return "$" + (System.Math.Abs(v - System.Math.Round(v)) < 1e-9 ? v.ToString("0", c) : v.ToString("0.00", c));
        }
    }
}
