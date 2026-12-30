using System;
using System.Collections.Generic;
using System.Linq;
using ClaudeVS.Core.Cli;
using ClaudeVS.Core.Tokens;

namespace ClaudeVS.Core.Tests
{
    internal static partial class Program
    {
        /// <summary>
        /// Hand-written prompts and the models that would do them well (Phase 148). They stand in for real ones, which PLAN 2.1 still
        /// wants: a real prompt goes in here only when its owner says that it may be published.
        /// </summary>
        private static readonly (string Prompt, string Models)[] RouterSamples =
        {
            // Simple
            ("rename _cnt to _count in this class", "haiku"),
            ("what does this method return?", "haiku"),
            ("fix the typo in the header", "haiku"),
            ("explain this regex", "haiku"),
            ("write a commit message for these changes", "haiku"),
            ("add XML comments to this method", "haiku"),
            ("remove unused usings", "haiku"),
            ("format this file", "haiku"),
            ("what is the default timeout of HttpClient?", "haiku"),
            ("where is OrderService registered?", "haiku sonnet"),
            ("преименувај го методот во GetTotals", "haiku"),
            ("објасни го овој метод", "haiku"),
            ("sto pravi ovaa klasa?", "haiku"),
            // Normal
            ("add a DELETE endpoint for orders", "sonnet"),
            ("write unit tests for PriceCalculator", "sonnet"),
            ("the build fails with CS0246, fix it", "sonnet"),
            ("make the grid sortable by date", "sonnet"),
            ("show a spinner while the list loads", "sonnet"),
            ("validate the email field before saving", "sonnet"),
            ("export the report to CSV with a header row", "sonnet"),
            ("the date picker shows yesterday for users in Auckland", "sonnet"),
            ("convert this controller to minimal APIs", "sonnet"),
            ("log every failed login with the user's IP", "sonnet"),
            ("cache the exchange rates for an hour", "sonnet"),
            ("replace Newtonsoft with System.Text.Json in this project", "sonnet opus"),
            ("the total is wrong when a discount is applied twice", "sonnet"),
            ("додади валидација на формата за регистрација", "sonnet"),
            ("popravi ja greskata pri zacuvuvanje", "sonnet"),
            // Hard
            ("find out why the service deadlocks under load", "opus"),
            ("redesign the plugin system so that plugins can be unloaded", "opus"),
            ("the worker sometimes processes the same message twice, find the cause", "opus"),
            ("memory grows by 200 MB an hour in production, find the leak", "opus"),
            ("split the monolith into modules with clear boundaries", "opus"),
            ("orders get corrupted when two users save at the same time", "opus"),
            ("the test fails about once in fifty runs, only on the build server", "opus"),
            ("review the authentication flow for security holes", "opus"),
            ("make the import ten times faster, it takes 40 minutes for 2 million rows", "opus"),
            ("move the whole solution to nullable reference types without breaking the public API", "opus"),
            ("истражи зошто сервисот замрзнува и предложи нова архитектура", "opus"),
            ("рефакторирај ја архитектурата на целото решение", "opus"),
        };

        private static void Test_Router_Samples()
        {
            // Not all of them can come out right on keywords alone: most hard ones have none. What must hold is that a
            // wrong pick is one the rules are unsure of (the Haiku router is asked then), and that hard work never gets Haiku or low effort.
            const int atLeast = 27; // measured on 2026-12-30: all simple and normal ones but 3, and 2 of the 12 hard ones
            var missed = new List<string>();
            foreach (var (prompt, models) in RouterSamples)
            {
                var d = R.Route(new RouteRequest { Prompt = prompt });
                bool right = models.Split(' ').Contains(d.Model.ToCli());
                True(right || d.Unsure, "wrong and sure of it: " + prompt + " → " + d);
                True(models != "opus" || d.Model != ModelChoice.Haiku && d.Effort != EffortChoice.Low, "hard work: " + prompt + " → " + d);
                True(models != "haiku" || d.Model != ModelChoice.Opus, "simple work: " + prompt + " → " + d);
                if (!right) missed.Add($"{models}, got {d.Model.ToCli()}/{d.Effort.ToCli()}{(d.Unsure ? " (unsure)" : "")}: {prompt} [{d.Reason}]");
            }
            True(RouterSamples.Length - missed.Count >= atLeast, $"{RouterSamples.Length - missed.Count} of {RouterSamples.Length} as expected; not:\n  " + string.Join("\n  ", missed));
        }
    }
}
