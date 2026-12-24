using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Cli
{
    public enum AgentTaskStatus { Running, Completed, Failed, Stopped }

    /// <summary>
    /// A subagent or a background shell command, as the CLI reports it in <c>task_*</c> system messages.
    /// </summary>
    public sealed class AgentTask
    {
        public string TaskId { get; set; }
        /// <summary>This run of it (2.1.358): an agent that is resumed keeps its task id and gets a new, later one.</summary>
        public string RunId { get; set; }
        /// <summary>The Agent (or Bash) tool call that started it; <c>background_tasks</c> takes this id.</summary>
        public string ToolUseId { get; set; }
        /// <summary>The agent that started this task (a subagent's own shell command or agent), or null.</summary>
        public string ParentTaskId { get; set; }
        public string Description { get; set; }
        /// <summary>"general-purpose", "Explore", … for agents; null for shell commands.</summary>
        public string SubagentType { get; set; }
        /// <summary>"local_agent", "local_bash", …</summary>
        public string TaskType { get; set; }
        public string Prompt { get; set; }
        public bool IsBackgrounded { get; set; }
        public AgentTaskStatus Status { get; set; } = AgentTaskStatus.Running;
        /// <summary>What it is doing now, e.g. "Running Sleep for 15 seconds" (task_progress).</summary>
        public string Activity { get; set; }
        public string LastToolName { get; set; }
        public long TotalTokens { get; set; }
        public int ToolUses { get; set; }
        /// <summary>How often its answer was cut off at the output limit and Claude Code asked for the rest (<see cref="ClaudeEventKind.OutputLimitRetry"/>).</summary>
        public int OutputRetries { get; set; }
        /// <summary>Tokens it spent reading files the main conversation already had (<see cref="Tokens.TurnFileActivity.LastReread"/>).</summary>
        public long RereadTokens { get; set; }
        /// <summary>Final summary (task_notification): the agent's answer or the command's description.</summary>
        public string Summary { get; set; }
        public DateTime StartedUtc { get; set; }
        public DateTime? EndedUtc { get; set; }
        /// <summary>Duration from the CLI's usage, when it has sent one.</summary>
        public long? ReportedDurationMs { get; set; }
        /// <summary>What its own requests cost so far (USD at API prices; 0 for shell commands or when none were seen).</summary>
        public double CostUsd { get; set; }
        /// <summary>The model its requests ran on (the last one seen), e.g. "claude-haiku-5-5"; null before the first.</summary>
        public string Model { get; set; }
        /// <summary>"haiku", "sonnet", "opus", "fable", or the model id when it is none of those; null when not known.</summary>
        public string ModelShort => Model == null ? null : Tokens.PriceTable.Family(Model) ?? Model;
        /// <summary>
        /// The model as Claude Code names it ("Haiku 4.5") when <paramref name="models"/> lists it, else <see cref="ModelShort"/>:
        /// an agent on an older or dearer model than you expect shows which.
        /// </summary>
        public string ModelName(ModelCatalog models) => Model == null ? null : models?.DisplayName(Model) ?? ModelShort;

        /// <summary>"$0.042", "$1.23" or "&lt;$0.001"; null when nothing was priced.</summary>
        public static string FormatCost(double usd)
        {
            if (usd <= 0) return null;
            if (usd < 0.001) return "<$0.001";
            return "$" + usd.ToString(usd < 1 ? "0.000" : "0.00", System.Globalization.CultureInfo.InvariantCulture);
        }

        public bool IsAgent => TaskType == "local_agent" || SubagentType != null;
        /// <summary>A shell command.</summary>
        public bool IsCommand => TaskType == "local_bash";

        /// <summary>An agent whose requests so far cost <paramref name="limitUsd"/> or more (0 or less: no limit).</summary>
        public bool CostsOver(double limitUsd) => IsAgent && limitUsd > 0 && CostUsd >= limitUsd;

        /// <summary>"Cost $0.620 so far, past your warning at $0.50: Stop ends it."; null under the limit.</summary>
        public string CostWarning(double limitUsd) => !CostsOver(limitUsd) ? null
            : $"Cost {FormatCost(CostUsd)} so far, past your warning at ${limitUsd.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}"
              + (IsRunning ? ": Stop ends it." : ".");
        public bool IsRunning => Status == AgentTaskStatus.Running;
        /// <summary>
        /// A running foreground agent or shell command started by Claude itself: it can be moved to the background (a command
        /// since Phase 142; 2.1.358 lists one after it has run for about 3 seconds).
        /// </summary>
        public bool CanMoveToBackground => IsRunning && (IsAgent || IsCommand) && !IsBackgrounded && ParentTaskId == null && ToolUseId != null;

        /// <summary>The first line of the description (a command's can be the whole command), at most 60 characters.</summary>
        public string ShortDescription()
        {
            string first = (Description ?? "").Trim().Split('\n')[0].Trim();
            return first.Length <= 60 ? first : TextCut.Head(first, 59).TrimEnd() + "…";
        }

        public TimeSpan Elapsed(DateTime nowUtc)
        {
            if (EndedUtc.HasValue) return EndedUtc.Value - StartedUtc;
            var local = nowUtc - StartedUtc;
            return ReportedDurationMs.HasValue && TimeSpan.FromMilliseconds(ReportedDurationMs.Value) > local ? TimeSpan.FromMilliseconds(ReportedDurationMs.Value) : local;
        }
    }

    /// <summary>
    /// Subagent requests priced one by one, by the Agent call they run under (<c>parent_tool_use_id</c>) and message
    /// id: the last copy of a message's usage is kept (a message streams more than once).
    /// </summary>
    public sealed class AgentRequestCosts
    {
        private readonly Dictionary<string, Dictionary<string, double>> _byCall = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _modelOf = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>The Agent calls priced so far.</summary>
        public IEnumerable<string> Calls => _byCall.Keys;

        /// <summary>
        /// A subagent's AssistantUsage, priced by <paramref name="price"/> (model, one request's usage → USD). False
        /// for anything else.
        /// </summary>
        public bool Observe(ClaudeEvent ev, Func<string, TokenUsage, double> price)
        {
            if (ev == null || !ev.IsSubagent || ev.Usage.IsEmpty || string.IsNullOrEmpty(ev.ParentToolUseId) || price == null) return false;
            if (!_byCall.TryGetValue(ev.ParentToolUseId, out var byMessage))
                _byCall[ev.ParentToolUseId] = byMessage = new Dictionary<string, double>(StringComparer.Ordinal);
            byMessage[ev.MessageId ?? "m" + byMessage.Count] = price(ev.Model, ev.Usage.AsRequest());
            if (!string.IsNullOrEmpty(ev.Model)) _modelOf[ev.ParentToolUseId] = ev.Model;
            return true;
        }

        /// <summary>What one Agent call's requests cost so far; 0 when none were seen.</summary>
        public double Of(string toolUseId) => toolUseId != null && _byCall.TryGetValue(toolUseId, out var m) ? m.Values.Sum() : 0;

        /// <summary>The model of one Agent call's last request; null when none was seen.</summary>
        public string ModelOf(string toolUseId) => toolUseId != null && _modelOf.TryGetValue(toolUseId, out var m) ? m : null;

        public void Remove(string toolUseId) { if (toolUseId != null) { _byCall.Remove(toolUseId); _modelOf.Remove(toolUseId); } }
        public void Clear() { _byCall.Clear(); _modelOf.Clear(); }
    }

    /// <summary>
    /// The session's subagents and background commands, built from the CLI's system messages (verified with Claude
    /// Code 2.1.318): <c>task_started</c>, <c>task_progress</c> (activity and usage), <c>task_updated</c> (a patch:
    /// <c>is_backgrounded</c>, <c>status</c>, <c>end_time</c>), <c>task_notification</c> (final status and summary)
    /// and <c>background_tasks_changed</c> (the running background tasks). Not thread-safe; use it on one thread.
    /// </summary>
    public sealed class AgentTaskList
    {
        private readonly List<AgentTask> _tasks = new List<AgentTask>();
        // A message can come before its task_started
        private readonly AgentRequestCosts _costs = new AgentRequestCosts();
        // Claude Code's own housekeeping ("ambient"): not shown
        private readonly HashSet<string> _ambient = new HashSet<string>(StringComparer.Ordinal);
        // What its last background_tasks_changed listed
        private HashSet<string> _listed = new HashSet<string>(StringComparer.Ordinal);

        public IReadOnlyList<AgentTask> Tasks => _tasks;
        public int RunningCount => _tasks.Count(t => t.IsRunning);
        public bool IsEmpty => _tasks.Count == 0;

        /// <summary>What runs in the background, without what those agents started themselves.</summary>
        public IReadOnlyList<AgentTask> InBackground => _tasks.Where(t => t.IsRunning && t.IsBackgrounded && t.ParentTaskId == null).ToList();

        /// <summary>"the agent “Find usages”", "2 agents and 1 command"; null when nothing runs in the background.</summary>
        public string InBackgroundText()
        {
            var tasks = InBackground;
            if (tasks.Count == 0) return null;
            if (tasks.Count == 1) return (tasks[0].IsAgent ? "the agent" : "the command") + (string.IsNullOrWhiteSpace(tasks[0].Description) ? "" : " “" + tasks[0].ShortDescription() + "”");
            int agents = tasks.Count(t => t.IsAgent), commands = tasks.Count - agents;
            return string.Join(" and ", new[] { agents == 0 ? null : agents + (agents == 1 ? " agent" : " agents"), commands == 0 ? null : commands + (commands == 1 ? " command" : " commands") }.Where(x => x != null));
        }

        /// <summary>
        /// Before something that ends the Claude Code process, and its background work with it (Phase 142):
        /// "A new chat stops what still runs in the background: the agent “Find usages”. Go on?"; null when nothing runs.
        /// </summary>
        public string EndsQuestion(string what) =>
            InBackgroundText() is string running ? $"{what} stops what still runs in the background: {running}.\n\nGo on?" : null;

        /// <summary>After Stop: what goes on in the background (Phase 142); null when nothing does.</summary>
        public string GoesOnAfterStop()
        {
            int n = InBackground.Count;
            return n == 0 ? null : "Still running in the background: " + InBackgroundText() + ". Claude goes on when " + (n == 1 ? "it is" : "they are") + " done; to end " + (n == 1 ? "it" : "them") + ", use Stop in the list above the box.";
        }

        public AgentTask Find(string taskId) => taskId == null ? null : _tasks.FirstOrDefault(t => t.TaskId == taskId);

        /// <summary>
        /// A subagent's AssistantUsage: <paramref name="price"/> (model, one request's usage → USD) prices it, and it
        /// counts toward the task its Agent call started. True when a task's cost changed.
        /// </summary>
        public bool ObserveRequest(ClaudeEvent ev, Func<string, TokenUsage, double> price)
        {
            if (!_costs.Observe(ev, price)) return false;
            var t = _tasks.FirstOrDefault(x => x.ToolUseId == ev.ParentToolUseId);
            if (t == null) return false;
            t.CostUsd = _costs.Of(t.ToolUseId);
            t.Model = _costs.ModelOf(t.ToolUseId) ?? t.Model;
            return true;
        }

        /// <summary>A subagent's answer was cut off at the output limit: counted on its task. True when a task changed.</summary>
        public bool ObserveRetry(ClaudeEvent ev)
        {
            if (ev?.Kind != ClaudeEventKind.OutputLimitRetry || !ev.IsSubagent || string.IsNullOrEmpty(ev.ParentToolUseId)) return false;
            var t = _tasks.FirstOrDefault(x => x.ToolUseId == ev.ParentToolUseId);
            if (t == null) return false;
            t.OutputRetries++;
            return true;
        }

        /// <summary>A subagent read a file the conversation already had: counted on its task. True when a task changed.</summary>
        public bool AddReread(string agentToolUseId, long tokens)
        {
            if (string.IsNullOrEmpty(agentToolUseId) || tokens <= 0) return false;
            var t = _tasks.FirstOrDefault(x => x.ToolUseId == agentToolUseId);
            if (t == null) return false;
            t.RereadTokens += tokens;
            return true;
        }

        /// <summary>The agent kind of the task started by <paramref name="agentToolUseId"/> ("Explore"), or null.</summary>
        public string SubagentTypeOf(string agentToolUseId) =>
            string.IsNullOrEmpty(agentToolUseId) ? null : _tasks.FirstOrDefault(x => x.ToolUseId == agentToolUseId)?.SubagentType;

        public static bool IsTaskMessage(JObject json)
        {
            if ((string)json?["type"] != "system") return false;
            switch ((string)json["subtype"])
            {
                case "task_started": case "task_progress": case "task_updated": case "task_notification": case "background_tasks_changed": return true;
                default: return false;
            }
        }

        /// <summary>Applies one system message; true when something changed.</summary>
        public bool Apply(JObject json, DateTime? nowUtc = null)
        {
            if (!IsTaskMessage(json)) return false;
            DateTime now = nowUtc ?? DateTime.UtcNow;
            string subtype = (string)json["subtype"];
            if (subtype == "background_tasks_changed") return ApplyBackgroundList(json["tasks"] as JArray, now);

            string id = (string)json["task_id"];
            if (string.IsNullOrEmpty(id)) return false;
            if (IsAmbient(json)) _ambient.Add(id);
            if (_ambient.Contains(id)) return _tasks.RemoveAll(x => x.TaskId == id) > 0;
            var t = Find(id);
            string run = (string)json["run_id"];
            if (t?.RunId != null && run != null && string.CompareOrdinal(run, t.RunId) < 0) return false; // late: of a run before
            if (t == null)
            {
                t = new AgentTask { TaskId = id, StartedUtc = now };
                _tasks.Add(t);
            }
            else if (subtype == "task_started" && !t.IsRunning && run != null && run != t.RunId)
            {
                // An agent that was sent a message goes on (Phase 142)
                t.Status = AgentTaskStatus.Running;
                t.StartedUtc = now;
                t.EndedUtc = null;
                t.ReportedDurationMs = null;
                t.Summary = null;
            }
            t.RunId = run ?? t.RunId;
            Fill(t, json);
            if (t.ToolUseId != null && _costs.Of(t.ToolUseId) is double priced && priced > 0) t.CostUsd = priced;
            t.Model = _costs.ModelOf(t.ToolUseId) ?? t.Model;
            switch (subtype)
            {
                case "task_started":
                    t.IsBackgrounded = json.Value<bool?>("is_backgrounded") ?? t.IsBackgrounded;
                    t.Prompt = (string)json["prompt"] ?? t.Prompt;
                    break;
                case "task_progress":
                    t.Activity = (string)json["description"] ?? t.Activity; // here the field holds the current step
                    t.LastToolName = (string)json["last_tool_name"] ?? t.LastToolName;
                    ApplyUsage(t, json["usage"] as JObject);
                    break;
                case "task_updated":
                    if (json["patch"] is JObject patch)
                    {
                        if (patch["is_backgrounded"] != null) t.IsBackgrounded = patch.Value<bool>("is_backgrounded");
                        if (patch["description"] != null) t.Description = (string)patch["description"];
                        if (patch["status"] != null) t.Status = ParseStatus((string)patch["status"]);
                        if (patch["end_time"] != null) t.EndedUtc = FromUnixMs(patch.Value<long?>("end_time")) ?? now;
                    }
                    break;
                case "task_notification":
                    t.Status = ParseStatus((string)json["status"]);
                    string summary = (string)json["summary"];
                    if (!string.IsNullOrWhiteSpace(summary) && summary != t.Description) t.Summary = summary.Trim();
                    ApplyUsage(t, json["usage"] as JObject);
                    break;
            }
            if (!t.IsRunning && t.EndedUtc == null) t.EndedUtc = now;
            if (!t.IsRunning) t.Activity = null;
            return true;
        }

        private static bool IsAmbient(JObject json) =>
            json["ambient"]?.Type == JTokenType.Boolean && (bool)json["ambient"] || json["skip_transcript"]?.Type == JTokenType.Boolean && (bool)json["skip_transcript"];

        /// <summary>
        /// The whole list of what runs in the background. Adds what we have not seen start (e.g. after the window was
        /// reopened); one that was listed and is gone has ended, though Claude Code didn't say how.
        /// </summary>
        private bool ApplyBackgroundList(JArray list, DateTime now)
        {
            bool changed = false;
            var listed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var o in list?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                string id = (string)o["task_id"];
                if (string.IsNullOrEmpty(id)) continue;
                listed.Add(id);
                if (IsAmbient(o))
                {
                    _ambient.Add(id);
                    changed |= _tasks.RemoveAll(x => x.TaskId == id) > 0;
                    continue;
                }
                _ambient.Remove(id); // the flag can change
                if (Find(id) != null) continue;
                var t = new AgentTask { TaskId = id, StartedUtc = now, IsBackgrounded = true };
                t.RunId = (string)o["run_id"];
                Fill(t, o);
                _tasks.Add(t);
                changed = true;
            }
            foreach (var t in _tasks.Where(t => t.IsRunning && t.IsBackgrounded && _listed.Contains(t.TaskId) && !listed.Contains(t.TaskId)))
            {
                t.Status = AgentTaskStatus.Stopped;
                t.EndedUtc = now;
                t.Activity = null;
                changed = true;
            }
            _listed = listed;
            return changed;
        }

        private static void Fill(AgentTask t, JObject json)
        {
            t.ToolUseId = (string)json["tool_use_id"] ?? t.ToolUseId;
            t.ParentTaskId = (string)json["parent_task_id"] ?? t.ParentTaskId;
            t.SubagentType = (string)json["subagent_type"] ?? t.SubagentType;
            t.TaskType = (string)json["task_type"] ?? t.TaskType;
            if ((string)json["subtype"] != "task_progress" && (string)json["subtype"] != "task_notification")
                t.Description = (string)json["description"] ?? t.Description;
        }

        private static void ApplyUsage(AgentTask t, JObject usage)
        {
            if (usage == null) return;
            t.TotalTokens = usage.Value<long?>("total_tokens") ?? t.TotalTokens;
            t.ToolUses = usage.Value<int?>("tool_uses") ?? t.ToolUses;
            t.ReportedDurationMs = usage.Value<long?>("duration_ms") ?? t.ReportedDurationMs;
        }

        public static AgentTaskStatus ParseStatus(string status)
        {
            switch ((status ?? "").ToLowerInvariant())
            {
                case "completed": case "success": return AgentTaskStatus.Completed;
                case "failed": case "error": return AgentTaskStatus.Failed;
                case "killed": case "stopped": case "cancelled": case "canceled": return AgentTaskStatus.Stopped;
                default: return AgentTaskStatus.Running;
            }
        }

        private static DateTime? FromUnixMs(long? ms) => ms.HasValue && ms.Value > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(ms.Value).UtcDateTime : (DateTime?)null;

        /// <summary>Tasks in start order, each child right under its parent, with its depth.</summary>
        public List<(AgentTask Task, int Depth)> Tree()
        {
            var result = new List<(AgentTask, int)>();
            var ids = new HashSet<string>(_tasks.Select(t => t.TaskId));
            void Add(AgentTask t, int depth)
            {
                result.Add((t, depth));
                foreach (var c in _tasks.Where(c => c.ParentTaskId == t.TaskId && c != t)) if (depth < 8) Add(c, depth + 1);
            }
            foreach (var root in _tasks.Where(t => t.ParentTaskId == null || !ids.Contains(t.ParentTaskId))) Add(root, 0);
            return result;
        }

        /// <summary>Drops finished tasks whose whole family has finished.</summary>
        public bool RemoveFinished()
        {
            int before = _tasks.Count;
            var keep = new HashSet<string>();
            foreach (var t in _tasks.Where(t => t.IsRunning))
                for (var x = t; x != null && keep.Add(x.TaskId); x = Find(x.ParentTaskId)) { }
            foreach (var t in _tasks.Where(t => !keep.Contains(t.TaskId) && t.ToolUseId != null)) _costs.Remove(t.ToolUseId);
            _tasks.RemoveAll(t => !keep.Contains(t.TaskId));
            return _tasks.Count != before;
        }

        public void Clear() { _tasks.Clear(); _costs.Clear(); _ambient.Clear(); _listed.Clear(); }

        /// <summary>"2 agents running · 1 done", for the panel's header.</summary>
        public string Headline()
        {
            int running = _tasks.Count(t => t.IsRunning);
            int done = _tasks.Count - running;
            int agents = _tasks.Count(t => t.IsRunning && t.IsAgent);
            int shells = running - agents;
            var parts = new List<string>();
            if (agents > 0) parts.Add(agents + (agents == 1 ? " agent" : " agents") + " running");
            if (shells > 0) parts.Add(shells + (shells == 1 ? " command" : " commands") + " running");
            if (done > 0) parts.Add(done + " done");
            return parts.Count == 0 ? "No tasks" : string.Join(" · ", parts);
        }
    }
}
