using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace ClaudeVS.Core.Tokens
{
    /// <summary>
    /// Prompts that say little by themselves and much about the one before (Phase 148): "yes, go ahead", "same for the others",
    /// "still doesn't work". English and Macedonian, in Cyrillic or Latin letters.
    /// </summary>
    public static class PromptCue
    {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

        /// <summary>Longer than this, a prompt says what it wants itself.</summary>
        private const int FollowUpChars = 80;

        // The whole prompt is made of these, with commas and full stops between them
        private static readonly string[] GoOn =
        {
            "yes", "yep", "yeah", "yup", "ok", "okay", "sure", "please", "thanks", "thank you", "right", "correct", "exactly", "agreed",
            "go ahead", "go on", "go for it", "do it", "do that", "do so", "do this", "do them all", "do both", "do all of them", "proceed", "continue", "carry on", "keep going", "next",
            "next one", "next step", "and then", "then", "now", "and", "all of them", "both", "try again", "again", "retry", "finish it", "finish", "the rest", "and the rest", "with the rest", "with that", "with it", "with the plan",
            "sounds good", "looks good", "lgtm", "good", "great", "perfect", "fine", "nice",
            @"(?:do )?(?:and )?(?:the )?same (?:for|with|to|in|on) (?:the |all |all the |those |these )?(?:others?|other ones?|rest|other [\w-]+|remaining(?: [\w-]+)?|next(?: [\w-]+)?|[\w./\\-]+)(?: too| as well)?",
            "да", "да да", "може", "ајде", "во ред", "добро", "супер", "одлично", "продолжи", "продолжи понатаму", "направи го", "направи го тоа", "направи така", "направи ги сите", "следно", "следното", "уште еднаш", "пробај пак", "пробај повторно", "те молам", "благодарам", "и", "сега", "сите",
            @"(?:направи )?(?:го )?(?:и )?исто(?:то)? (?:за|со|во|на) (?:другите|останатите|сите|сите други|[\w./\\-]+)",
            "da", "moze", "mozhe", "ajde", "vo red", "dobro", "super", "odlicno", "prodolzi", "prodolzhi", "napravi go", "napravi go toa", "napravi taka", "sledno", "probaj pak", "te molam",
            @"(?:napravi )?(?:go )?(?:i )?isto(?:to)? (?:za|so|vo|na) (?:drugite|ostanatite|site|[\w./\\-]+)",
        };

        private static readonly Regex FollowUp = new Regex(@"^[\s\p{P}\p{S}\p{Cs}]*(?:" + string.Join("|", GoOn.OrderByDescending(g => g.Length)) + @")(?:[\s,.!;:…-]+(?:" + string.Join("|", GoOn.OrderByDescending(g => g.Length)) + @"))*[\s\p{P}\p{S}\p{Cs}]*$", Options);

        private static readonly Regex Failed = new Regex(string.Join("|", new[]
        {
            // "still doesn't work", "it's still broken", "still getting the same error"
            @"\bstill\s+(?:(?:doesn|don|isn|aren|can|won|didn|wasn)['’]?t|does not|do not|is not|are not|cannot|did not|not|no|fail\w*|broken|wrong|crash\w*|hang\w*|freez\w*|throw\w*|the same|same|get\w*|see\w*|shows?|happen\w*|an? error|errors?|there|red)\b",
            // "that didn't work", "it doesn't help"
            @"^\W*(?:no\W+|nope\W+|sorry\W+|hmm\W+)?(?:that|it|this|your (?:fix|change|solution))\s+(?:(?:didn|doesn|hasn)['’]?t|did not|does not|has not)\s+(?:work|help|fix|solve|change|compile|build|worked|helped|fixed)\w*",
            @"^\W*(?:no\W+)?(?:didn|doesn)['’]?t (?:work|help)\b", @"^\W*(?:did|does) not (?:work|help)\b",
            @"\b(?:the\s+)?same (?:error|problem|issue|exception|result|bug|failure)(?: again| as before)?\W*$", @"\bnot fixed\b", @"\bit(?:['’]s| is| got) (?:even )?worse\b", @"\b(?:you|that|this) (?:just )?broke\b",
            @"(?:с[еèѐ] уште|сеуште|уште|пак|повторно) не (?:работи|се |е |помага|компајлира)", @"^\W*(?:не работи|не помогна|не успеа)", @"ист(?:ата грешка|иот проблем)",
            @"\b(?:se uste|seuste|se ushte|seushte|uste|ushte|pak|povtorno) ne (?:raboti|se |e |pomaga|kompajlira)", @"^\W*ne (?:raboti|pomogna|uspea)\b", @"\bist(?:ata gre[sš]h?ka|iot problem)\b",
        }), Options);

        /// <summary>Only says to go on: "yes, go ahead", "continue", "same for the others".</summary>
        public static bool IsFollowUp(string prompt)
        {
            string p = (prompt ?? "").Trim();
            return p.Length > 0 && p.Length <= FollowUpChars && FollowUp.IsMatch(p);
        }

        /// <summary>Says that the last answer didn't do it: "still doesn't work", "that didn't help", "same error".</summary>
        public static bool IsFailedAttempt(string prompt) => !string.IsNullOrWhiteSpace(prompt) && Failed.IsMatch(prompt.Trim());
    }
}
