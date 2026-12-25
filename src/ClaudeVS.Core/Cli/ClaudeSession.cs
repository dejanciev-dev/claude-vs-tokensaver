using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ClaudeVS.Core.Tokens;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeVS.Core.Cli
{
    /// <summary>
    /// One long-running <c>claude</c> process in stream-json mode. Keeping the process alive between
    /// prompts keeps the prompt cache warm (cache reads cost ~10% of normal input tokens).
    /// Events are raised on a background thread — marshal to the UI thread yourself.
    /// </summary>
    public sealed class ClaudeSession : IDisposable
    {
        private readonly object _gate = new object();
        // Set once the process is ready for a prompt (initialize sent), so it can be read without _gate: starting one can take
        // seconds (Phase 145), and the UI thread asks IsRunning meanwhile.
        private volatile Process _process;
        private volatile StreamWriter _stdin;
        private ClaudeStreamParser _parser;
        private bool _disposed;

        public ClaudeSession(ClaudeLaunchOptions options)
        {
            Options = options ?? throw new ArgumentNullException(nameof(options));
        }

        public ClaudeLaunchOptions Options { get; }
        public string SessionId => _parser?.SessionId ?? Options.ResumeSessionId;
        /// <summary>Whether the process runs; answers at once, also while it is being started (false until then).</summary>
        public bool IsRunning => Runs(_process);
        private static bool Runs(Process p) { try { return p != null && !p.HasExited; } catch (InvalidOperationException) { return false; } }
        /// <summary>The claude process id while it runs (to tell our own sessions apart in the CLI's registry).</summary>
        public int? ProcessId { get { var p = _process; try { return Runs(p) ? p.Id : (int?)null; } catch (InvalidOperationException) { return null; } } }
        // Written by the stdout reader and process-exit threads, read from the UI thread.
        private volatile bool _isBusy;
        public bool IsBusy { get => _isBusy; private set => _isBusy = value; }
        /// <summary>Model alias the running process uses right now (after any set_model).</summary>
        public ModelChoice CurrentModel { get; private set; }
        public EffortChoice CurrentEffort { get; private set; }
        /// <summary>
        /// The effort Claude Code says it applies (<c>get_settings</c>' <c>applied.effort</c>, read by <see cref="GetSettingsAsync"/> and after
        /// each <see cref="SetEffortAsync"/>): after any cap, also one an organization sets per model. Null until read for this process.
        /// </summary>
        public string AppliedEffort { get; private set; }

        public event EventHandler<ClaudeEvent> EventReceived;
        public event EventHandler<int> Exited;
        /// <summary>Every raw protocol line, for diagnostics. Raised on background threads.</summary>
        public event EventHandler<RawLineEventArgs> RawLine;

        /// <summary>Starts the process unless it runs. Blocks until it has started, which can take seconds: call it off the UI thread.</summary>
        public void Start()
        {
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(ClaudeSession));
                if (_process != null && !_process.HasExited) return;

                string exe = ClaudeCliLocator.Resolve(Options.ClaudePath);
                if (exe == null)
                    throw new FileNotFoundException("Claude Code CLI not found. Install it (https://claude.com/product/claude-code) or set its path under Tools > Options > Claude Code.");

                string args = ClaudeArgsBuilder.Build(Options);
                var psi = new ProcessStartInfo
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WorkingDirectory = string.IsNullOrEmpty(Options.WorkingDirectory) ? Environment.CurrentDirectory : Options.WorkingDirectory,
                    StandardOutputEncoding = new UTF8Encoding(false),
                    StandardErrorEncoding = new UTF8Encoding(false),
                };
                foreach (var kv in Options.Environment()) psi.EnvironmentVariables[kv.Key] = kv.Value; // file checkpoints, no forks

                // npm installs a .cmd shim on Windows, which cannot be started directly without a shell.
                if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
                {
                    psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
                    psi.Arguments = "/d /s /c \"" + ClaudeArgsBuilder.Quote(exe) + " " + args + "\"";
                }
                else
                {
                    psi.FileName = exe;
                    psi.Arguments = args;
                }

                _parser = new ClaudeStreamParser();
                var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
                p.Exited += (s, e) => { IsBusy = false; FailPending(); Exited?.Invoke(this, SafeExitCode(p)); };
                BeforeLaunch?.Invoke();
                p.Start();
                // stdin must be UTF-8 without BOM. .NET Framework would otherwise use the console code page
                // (netstandard2.0 has no StandardInputEncoding), so wrap the raw stream ourselves.
                var stdin = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                // The initialize request goes first (nobody else writes before _process is set), as the Agent SDK does: it registers our hooks (with
                // EditNotesHook), and its answer carries the output styles and the models' full IDs (Haiku in plan mode).
                {
                    var initRequest = BuildInitialize(Options.EditNotesHook, Options.PersonAnswers);
                    // Its answer carries the output styles (and more); keep it for GetOutputStylesAsync.
                    var tcs = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _pending[(string)initRequest["request_id"]] = tcs;
                    _initialize = tcs.Task;
                    tcs.Task.ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion && ModelCatalog.Parse(t.Result) is ModelCatalog c) Models = c; },
                        TaskContinuationOptions.ExecuteSynchronously);
                    string init = initRequest.ToString(Formatting.None);
                    RaiseRaw(RawLineDirection.Stdin, init);
                    stdin.WriteLine(init);
                }
                // MCP servers turned off in this conversation stay off in a new process (a restart in place, a crash)
                foreach (string server in McpServersOff)
                {
                    string toggle = new JObject { ["type"] = "control_request", ["request_id"] = Guid.NewGuid().ToString("N"), ["request"] = McpToggle(server, false) }.ToString(Formatting.None);
                    RaiseRaw(RawLineDirection.Stdin, toggle);
                    stdin.WriteLine(toggle);
                }
                CurrentModel = Options.Model;
                CurrentEffort = Options.Effort;
                AppliedEffort = null; // a new process: read again
                _modelIdPinned = false; // a new process: switch Haiku to its full ID before the first prompt
                _stdin = stdin;
                _process = p;

                var stdout = p.StandardOutput;
                var stderr = p.StandardError;
                Task.Run(() => ReadLoop(stdout, isError: false));
                Task.Run(() => ReadLoop(stderr, isError: true));
            }
        }

        /// <summary>Send a user prompt. Starts (or restarts with --resume) the process if needed.</summary>
        public async Task SendPromptAsync(string text, CancellationToken ct = default) => await SendPromptAsync(text, null, ct).ConfigureAwait(false);

        /// <summary>
        /// Sends a prompt with our own message id. The CLI keeps it as the message's uuid (verified with 2.1.317), so
        /// it can later be passed to <see cref="RewindFilesAsync"/>.
        /// </summary>
        public async Task SendPromptAsync(string text, string messageId, CancellationToken ct = default) =>
            await SendPromptAsync(text, messageId, null, ct).ConfigureAwait(false);

        /// <summary>Sends a prompt with images (base64 content blocks before the text, as the API recommends).</summary>
        public async Task SendPromptAsync(string text, string messageId, IReadOnlyList<Context.PromptImage> images, CancellationToken ct = default)
        {
            var sent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _sending = sent.Task;
            try
            {
                bool started = await EnsureRunningAsync().ConfigureAwait(false);
                if (started && !ThinkingEnabled) await SendThinkingAsync().ConfigureAwait(false); // there is no launch flag for it
                await PinModelIdAsync().ConfigureAwait(false); // before the first prompt: plan mode keeps Haiku
                IsBusy = true;
                await WriteLineAsync(BuildUserMessage(text, messageId, images, TakeStrandedNotes())).ConfigureAwait(false);
            }
            finally { sent.TrySetResult(true); }
        }

        private volatile Task _sending; // the last prompt, until it is written

        /// <param name="preface">Text for Claude ahead of the prompt, in its own block (a note about a stopped edit); null for none.</param>
        public static string BuildUserMessage(string text, string messageId, IReadOnlyList<Context.PromptImage> images = null, string preface = null)
        {
            var o = new JObject { ["type"] = "user" };
            if (!string.IsNullOrEmpty(messageId)) o["uuid"] = messageId;
            var content = new JArray();
            foreach (var img in images ?? Array.Empty<Context.PromptImage>())
            {
                if (string.IsNullOrEmpty(img?.Base64) || string.IsNullOrEmpty(img.MediaType)) continue;
                content.Add(new JObject
                {
                    ["type"] = "image",
                    ["source"] = new JObject { ["type"] = "base64", ["media_type"] = img.MediaType, ["data"] = img.Base64 },
                });
            }
            if (!string.IsNullOrWhiteSpace(preface)) content.Add(new JObject { ["type"] = "text", ["text"] = preface });
            if (!string.IsNullOrWhiteSpace(text) || content.Count == 0) // an image alone needs no (empty) text block
                content.Add(new JObject { ["type"] = "text", ["text"] = text ?? "" });
            o["message"] = new JObject { ["role"] = "user", ["content"] = content };
            return o.ToString(Formatting.None);
        }

        /// <summary>
        /// Puts files back the way they were before the prompt with id <paramref name="messageId"/> (control request
        /// <c>rewind_files</c>; needs <see cref="ClaudeLaunchOptions.EnableFileCheckpointing"/>). A dry run reports
        /// which files would change without touching them. The conversation itself is not rewound.
        /// </summary>
        public async Task<RewindResult> RewindFilesAsync(string messageId, bool dryRun)
        {
            try
            {
                await EnsureRunningAsync().ConfigureAwait(false); // e.g. a resumed conversation before its first prompt; starting makes no model call
                var r = await RequestAsync(new JObject { ["subtype"] = "rewind_files", ["user_message_id"] = messageId, ["dry_run"] = dryRun }, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                return r == null ? new RewindResult { Error = "Claude did not answer the rewind request." } : RewindResult.Parse(r);
            }
            catch (InvalidOperationException ex) { return new RewindResult { Error = ex.Message }; }
        }

        /// <summary>
        /// Takes back a prompt Claude hasn't started on, by the id it was sent with (control request
        /// <c>cancel_async_message</c>, verified with 2.1.358). False when Claude Code has already started on it, doesn't
        /// know the request, or isn't running.
        /// </summary>
        public async Task<bool> TakeBackPromptAsync(string messageId)
        {
            if (string.IsNullOrEmpty(messageId)) return false;
            try
            {
                var r = await RequestAsync(new JObject { ["subtype"] = "cancel_async_message", ["message_uuid"] = messageId }, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                return r.Flag("cancelled");
            }
            catch (InvalidOperationException) { return false; }
        }

        /// <summary>
        /// Stops the turn. While a prompt is still on its way (the process is being started for it), the interrupt follows it:
        /// ahead of it, it would stop nothing.
        /// </summary>
        public async Task InterruptAsync()
        {
            var sending = _sending;
            if (sending != null) await sending.ConfigureAwait(false);
            await SendControlAsync(new JObject { ["subtype"] = "interrupt" }).ConfigureAwait(false);
        }

        /// <summary>
        /// Ends the process but not the conversation: the next prompt starts it again with <c>--resume</c>, so Claude
        /// Code reads its settings afresh (an <c>env</c> just written) and carries on. Closes stdin (a clean exit, code
        /// 0) and kills the process after 2 s. Blocks for that long at most: call it off the UI thread.
        /// </summary>
        public void StopProcess()
        {
            lock (_gate)
            {
                var p = _process;
                if (_disposed || !Runs(p)) return;
                _process = null; // from here on the next prompt starts a new one (it waits for _gate)
                try
                {
                    _stdin?.Close();
                    if (!p.WaitForExit(2000)) p.Kill();
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                catch (IOException) { }
            }
        }

        /// <summary>
        /// Stops one subagent or background command (control request <c>stop_task</c>, verified with 2.1.318; the
        /// tasks it started stop too). Throws <see cref="InvalidOperationException"/> when the CLI refuses.
        /// </summary>
        public Task StopTaskAsync(string taskId) =>
            RequestAsync(new JObject { ["subtype"] = "stop_task", ["task_id"] = taskId }, TimeSpan.FromSeconds(15));

        /// <summary>
        /// What a background command has printed so far, or printed until it ended. Null when the process isn't running or
        /// doesn't answer; throws <see cref="InvalidOperationException"/> when Claude Code refuses (not a command's id, or an
        /// older version).
        /// </summary>
        public async Task<TaskOutput> GetTaskOutputAsync(string taskId) =>
            TaskOutput.Parse(await RequestAsync(new JObject { ["subtype"] = "get_task_output", ["task_id"] = taskId }, TimeSpan.FromSeconds(10)).ConfigureAwait(false));

        /// <summary>
        /// Asks on the side (<see cref="SideExchange.Request"/>, verified with 2.1.358): answered from the conversation, without
        /// tools, also during a turn and before the first one, and not kept in it. A model call, billed with the next result.
        /// Starts the process if needed. Null without an answer; throws <see cref="InvalidOperationException"/> when Claude
        /// Code refuses (an older version).
        /// </summary>
        public async Task<SideAnswer> AskAsideAsync(JObject request)
        {
            await EnsureRunningAsync().ConfigureAwait(false);
            return SideAnswer.Parse(await RequestAsync(request, TimeSpan.FromMinutes(3)).ConfigureAwait(false));
        }

        /// <summary>
        /// Gives the session a name in Claude Code too (control request <c>rename_session</c>, verified with 2.1.358; no model
        /// call): it answers with <see cref="ClaudeEventKind.Named"/>. Nothing when the process isn't running: it gets the
        /// name with <c>--name</c> when it starts, and so does a restarted one. Claude Code takes no empty name.
        /// </summary>
        public Task RenameAsync(string name)
        {
            Options.SessionName = name;
            if (string.IsNullOrWhiteSpace(name)) return Task.CompletedTask;
            return RequestAsync(new JObject { ["subtype"] = "rename_session", ["title"] = name, ["source"] = "host" }, TimeSpan.FromSeconds(10));
        }

        /// <summary>
        /// Moves a running foreground agent or command to the background (control request <c>background_tasks</c> with the
        /// tool call's id, verified with 2.1.318 for an agent and 2.1.358 for a command): Claude gets on with the turn and
        /// is told when it finishes.
        /// True when the CLI says it was moved.
        /// </summary>
        public async Task<bool> MoveToBackgroundAsync(string toolUseId)
        {
            var r = await RequestAsync(new JObject { ["subtype"] = "background_tasks", ["tool_use_id"] = toolUseId }, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            return r != null && (r.Value<bool?>("backgrounded") ?? true);
        }

        /// <summary>
        /// A typed <c>/model</c> already switched Claude Code (Phase 123): the session takes that model as its own, so
        /// the next <see cref="SetModelAsync"/> switches only when another is asked for, and a restart keeps it.
        /// </summary>
        public void TookModel(ModelChoice model)
        {
            if (model == ModelChoice.Auto) return;
            CurrentModel = model;
            Options.Model = model;
        }

        /// <summary>
        /// A typed <c>/effort</c> already set Claude Code's effort (Phase 126): the session takes it as its own, so the
        /// next <see cref="SetEffortAsync"/> changes it only when another is asked for, and a restart keeps it.
        /// </summary>
        public void TookEffort(EffortChoice effort)
        {
            CurrentEffort = effort;
            Options.Effort = effort;
        }

        /// <summary>
        /// Switch model on the running process (no restart). NOTE: a model switch starts a new prompt cache. Null when it
        /// was switched (or was that model already); Claude Code's refusal when it wasn't (Phase 134): the model stays
        /// <see cref="CurrentModel"/>, so the next prompt asks again.
        /// </summary>
        public async Task<ControlRefusedException> SetModelAsync(ModelChoice model)
        {
            await StartedAsync().ConfigureAwait(false);
            if (model == ModelChoice.Auto || model == CurrentModel) return null;
            if (!IsRunning) { Options.Model = model; CurrentModel = model; return null; }
            string arg = await ModelArgAsync(model).ConfigureAwait(false);
            try { await RequestAsync(new JObject { ["subtype"] = "set_model", ["model"] = arg }, ModelSwitchWait).ConfigureAwait(false); }
            catch (ControlRefusedException ex) { return ex; }
            CurrentModel = model;
            await GetSettingsAsync().ConfigureAwait(false); // a cap can be per model: the effort applied may change with it
            return null;
        }

        // ---- Haiku in plan mode ----
        // Claude Code turns the alias "haiku" into "sonnet" in plan mode (as "opusplan" into "opus"), and only the alias
        // (verified with 2.1.328): with the full ID, plan mode answers with Haiku. The ID comes from the initialize answer.

        private volatile bool _modelIdPinned;

        /// <summary>
        /// The full model ID Claude Code resolves <paramref name="alias"/> to, from the <c>initialize</c> answer's
        /// <c>models</c> (<c>{"value": "haiku", "resolvedModel": "claude-haiku-5-5"}</c>, 2.1.328); null when not listed.
        /// </summary>
        public static string ResolvedModelId(JObject initializeResponse, string alias) =>
            ModelCatalog.Parse(initializeResponse)?.ResolvedId(alias);

        /// <summary>
        /// The models Claude Code offers (names, IDs, effort levels), from the last <c>initialize</c> answer; null until
        /// one has come, or from a Claude Code without the list. Kept across restarts.
        /// </summary>
        public ModelCatalog Models { get; private set; }

        /// <summary>
        /// The commands Claude Code has (Phase 144), from the last <c>initialize</c> answer or <c>commands_changed</c>; null
        /// until one has come, or from a Claude Code without the list. Kept across restarts.
        /// </summary>
        public CommandCatalog Commands { get; private set; }

        /// <summary>What <c>set_model</c> gets for <paramref name="model"/>: Haiku's full ID when the initialize answer gave it, else the alias.</summary>
        private async Task<string> ModelArgAsync(ModelChoice model)
        {
            if (model != ModelChoice.Haiku || _initialize == null) return model.ToCli();
            var done = await Task.WhenAny(_initialize, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
            if (done != _initialize) return model.ToCli();
            return ResolvedModelId(await _initialize.ConfigureAwait(false), model.ToCli()) ?? model.ToCli();
        }

        /// <summary>
        /// Once per process: started on Haiku, switch to its full ID before the first prompt (see above). Claude Code
        /// checks the ID with the API; when it couldn't (2.1.358: <c>check_unreachable</c>), the model isn't changed and
        /// plan mode would go on with Sonnet, at many times the price (Phase 134): asked once more, then again before
        /// the next prompt.
        /// </summary>
        private async Task PinModelIdAsync()
        {
            if (_modelIdPinned) return;
            _modelIdPinned = true;
            if (CurrentModel != ModelChoice.Haiku) return;
            string arg = await ModelArgAsync(ModelChoice.Haiku).ConfigureAwait(false);
            if (arg == ModelChoice.Haiku.ToCli()) return;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (await RequestAsync(new JObject { ["subtype"] = "set_model", ["model"] = arg }, ModelSwitchWait).ConfigureAwait(false) != null) return;
                    break; // no answer in time
                }
                catch (ControlRefusedException ex)
                {
                    if (ex.Code != ControlRefusedException.CheckUnreachable) return; // asking again wouldn't help
                }
            }
            _modelIdPinned = false;
        }

        /// <summary>
        /// How long a prompt waits for the answer to <c>set_model</c>. Claude Code answers it before it reads the prompt,
        /// so waiting costs no time; the limit is for one that never answers.
        /// </summary>
        private static readonly TimeSpan ModelSwitchWait = TimeSpan.FromSeconds(10);

        /// <summary>
        /// The effort for the next turns: on a running process with <c>apply_flag_settings</c> and the settings key
        /// <c>effortLevel</c>. (Sent as <c>effort</c>, 2.1.326 accepts it and changes nothing: the turns stay at the launch
        /// effort and <c>get_settings</c>' <c>applied.effort</c> doesn't move; with <c>effortLevel</c> both follow.)
        /// </summary>
        public const string EffortSettingKey = "effortLevel";

        public async Task SetEffortAsync(EffortChoice effort)
        {
            await StartedAsync().ConfigureAwait(false);
            if (effort == EffortChoice.Auto || effort == CurrentEffort) return;
            if (!IsRunning) { Options.Effort = effort; CurrentEffort = effort; return; }
            await SendControlAsync(new JObject { ["subtype"] = "apply_flag_settings", ["settings"] = new JObject { [EffortSettingKey] = effort.ToCli() } }).ConfigureAwait(false);
            CurrentEffort = effort;
            await GetSettingsAsync().ConfigureAwait(false); // what Claude Code applies now (no model call)
        }

        /// <summary>
        /// Switch permission mode on the running process (control request <c>set_permission_mode</c>, verified with
        /// Claude Code 2.1.316); before the process starts, the mode is used for the launch.
        /// </summary>
        public async Task SetPermissionModeAsync(PermissionModeChoice mode)
        {
            Options.PermissionMode = mode;
            await StartedAsync().ConfigureAwait(false); // one being started may have the old mode
            if (!IsRunning) return;
            string id = Guid.NewGuid().ToString("N");
            _modeSwitches[id] = true;
            await SendControlAsync(new JObject { ["subtype"] = "set_permission_mode", ["mode"] = mode.ToControl() }, id).ConfigureAwait(false);
        }

        // Mode switches Claude Code hasn't answered yet. It says each new mode after its answer: while a later switch is on
        // its way, the mode it says is already an old one.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _modeSwitches =
            new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();

        /// <summary>Extended thinking on or off (control request <c>set_max_thinking_tokens</c>; 0 = off, null = default).</summary>
        public bool ThinkingEnabled { get; private set; } = true;

        public async Task SetThinkingAsync(bool enabled)
        {
            ThinkingEnabled = enabled;
            await StartedAsync().ConfigureAwait(false);
            if (!IsRunning) return; // applied right after the process starts
            await SendThinkingAsync().ConfigureAwait(false);
        }

        private Task SendThinkingAsync() =>
            SendControlAsync(new JObject { ["subtype"] = "set_max_thinking_tokens", ["max_thinking_tokens"] = ThinkingEnabled ? JValue.CreateNull() : new JValue(0) });

        /// <summary>
        /// Answer a <see cref="ClaudeEventKind.PermissionRequest"/>. <paramref name="updatedPermissions"/> (with allow)
        /// are permission updates for the CLI to save, such as <see cref="PermissionPrompt.AlwaysAllow"/>.
        /// </summary>
        /// <summary>
        /// The rules an answer allows for this session only (<c>{type: "addRules", behavior: "allow", destination:
        /// "session", rules: [{toolName, ruleContent}]}</c>), as <c>--allowedTools</c> writes them: <c>Bash(mkdir -p out)</c>,
        /// or the tool alone without content.
        /// </summary>
        public static List<string> SessionRules(JArray updatedPermissions)
        {
            var rules = new List<string>();
            foreach (var u in updatedPermissions?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                if ((string)u["type"] != "addRules" || (string)u["behavior"] != "allow" || (string)u["destination"] != "session") continue;
                foreach (var r in (u["rules"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                {
                    string tool = (string)r["toolName"], content = (string)r["ruleContent"];
                    if (string.IsNullOrWhiteSpace(tool)) continue;
                    rules.Add(string.IsNullOrEmpty(content) ? tool : tool + "(" + content + ")");
                }
            }
            return rules;
        }

        public Task RespondToPermissionAsync(string requestId, JObject originalInput, bool allow, string denyMessage = null, JArray updatedPermissions = null)
        {
            JObject response = allow
                ? new JObject { ["behavior"] = "allow", ["updatedInput"] = originalInput ?? new JObject() }
                : new JObject { ["behavior"] = "deny", ["message"] = denyMessage ?? "The user denied this action." };
            if (allow && updatedPermissions != null && updatedPermissions.Count > 0)
            {
                response["updatedPermissions"] = updatedPermissions;
                // Kept for a new process of this conversation (a restart in place, a crash): Claude Code forgets them
                lock (Options.SessionAllowRules)
                    foreach (string rule in SessionRules(updatedPermissions))
                        if (!Options.SessionAllowRules.Contains(rule)) Options.SessionAllowRules.Add(rule);
            }
            var payload = new JObject
            {
                ["type"] = "control_response",
                ["response"] = new JObject { ["subtype"] = "success", ["request_id"] = requestId, ["response"] = response },
            };
            return WriteLineAsync(payload.ToString(Formatting.None));
        }

        /// <summary>Your answer to an MCP server's question (<see cref="McpQuestion.Accept"/> or <see cref="McpQuestion.Decline"/>).</summary>
        public Task AnswerMcpQuestionAsync(string requestId, JObject answer) => WriteLineAsync(new JObject
        {
            ["type"] = "control_response",
            ["response"] = new JObject { ["subtype"] = "success", ["request_id"] = requestId, ["response"] = answer },
        }.ToString(Formatting.None));

        private async Task SendControlAsync(JObject request, string id = null)
        {
            await StartedAsync().ConfigureAwait(false);
            if (!IsRunning) return;
            var payload = new JObject { ["type"] = "control_request", ["request_id"] = id ?? Guid.NewGuid().ToString("N"), ["request"] = request };
            await WriteLineAsync(payload.ToString(Formatting.None)).ConfigureAwait(false);
        }

        // Control requests waiting for their control_response, by request id.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<JObject>> _pending =
            new System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<JObject>>();

        /// <summary>
        /// Sends a control request and waits for the CLI's answer. Null when the process is not running, exits, or
        /// does not answer in time; throws <see cref="InvalidOperationException"/> when the CLI answers with an error.
        /// </summary>
        public async Task<JObject> RequestAsync(JObject request, TimeSpan timeout)
        {
            await StartedAsync().ConfigureAwait(false);
            if (!IsRunning) return null;
            string id = Guid.NewGuid().ToString("N");
            var tcs = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;
            try
            {
                await WriteLineAsync(new JObject { ["type"] = "control_request", ["request_id"] = id, ["request"] = request }.ToString(Formatting.None)).ConfigureAwait(false);
                var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout)).ConfigureAwait(false);
                return done == tcs.Task ? await tcs.Task.ConfigureAwait(false) : null;
            }
            finally { _pending.TryRemove(id, out _); }
        }

        /// <summary>
        /// What fills the context window, by category (control request <c>get_context_usage</c>; no model call,
        /// verified with 2.1.317). Null when the process is not running.
        /// </summary>
        public async Task<ContextUsage> GetContextUsageAsync()
        {
            var r = await RequestAsync(new JObject { ["subtype"] = "get_context_usage" }, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            return r == null ? null : ContextUsage.Parse(r);
        }

        /// <summary>Claude Code's merged settings, the few the chat follows (<c>get_settings</c>, no model call). Null when the process is not running or doesn't answer.</summary>
        public async Task<ClaudeSettings> GetSettingsAsync(bool start = false)
        {
            if (start) await EnsureRunningAsync().ConfigureAwait(false); // starting makes no model call
            var r = await RequestAsync(new JObject { ["subtype"] = "get_settings" }, TimeSpan.FromSeconds(start ? 20 : 10)).ConfigureAwait(false);
            if (r == null) return null;
            var s = ClaudeSettings.Parse(r);
            if (s.AppliedEffort != null) AppliedEffort = s.AppliedEffort;
            return s;
        }

        /// <summary>The /skills rows (no model call; starts the process if needed). Null when the CLI does not answer.</summary>
        public async Task<List<SkillRow>> GetSkillsAsync()
        {
            await EnsureRunningAsync().ConfigureAwait(false);
            var r = await RequestAsync(new JObject { ["subtype"] = "get_skills_dialog" }, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            return r == null ? null : SkillRow.ParseDialog(r);
        }

        /// <summary>
        /// Whether Claude Code has the command <paramref name="name"/> (without the '/'), after it has read its commands again
        /// if it didn't list it: one added while it runs works from then on (Phase 144, verified with 2.1.358). Starts the
        /// process if needed; no model call. Null when it can't be said (an older Claude Code, or no answer).
        /// </summary>
        public async Task<bool?> HasCommandAsync(string name)
        {
            await EnsureRunningAsync().ConfigureAwait(false);
            var init = _initialize;
            if (init == null || await Task.WhenAny(init, Task.Delay(TimeSpan.FromSeconds(20))).ConfigureAwait(false) != init) return null;
            try
            {
                await init.ConfigureAwait(false);
                if (Commands == null) return null;
                if (Commands.Find(name) != null) return true;
                if (await ReloadSkillsAsync().ConfigureAwait(false) == null) return null;
            }
            catch (InvalidOperationException) { return null; } // refused, or the process has ended
            return Commands.Find(name) != null; // the new list comes ahead of the answer
        }

        /// <summary>Re-reads skills after their settings changed, so this session uses the new states.</summary>
        public async Task<JObject> ReloadSkillsAsync()
        {
            var asked = DateTime.UtcNow;
            var r = await RequestAsync(new JObject { ["subtype"] = "reload_skills" }, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            if (r != null && Commands is CommandCatalog c) c.ReadUtc = asked; // no new list comes when nothing changed
            return r;
        }

        /// <summary>MCP servers and their status (no model call; starts the process if needed).</summary>
        public async Task<List<McpServerRow>> GetMcpServersAsync()
        {
            await EnsureRunningAsync().ConfigureAwait(false);
            var r = await RequestAsync(new JObject { ["subtype"] = "mcp_status" }, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            return r == null ? null : McpServerRow.ParseStatus(r);
        }

        // ---- The CLI's dialogs (no model call; each starts the process if needed) ----

        private Task<JObject> _initialize;
        private string _outputStyleSet;

        private async Task<JObject> DialogAsync(string subtype)
        {
            await EnsureRunningAsync().ConfigureAwait(false);
            return await RequestAsync(new JObject { ["subtype"] = subtype }, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        }

        /// <summary>/status rows. Null when the CLI does not answer.</summary>
        public async Task<List<StatusRow>> GetStatusAsync() { var r = await DialogAsync("get_status").ConfigureAwait(false); return r == null ? null : StatusRow.Parse(r); }

        public async Task<List<PermissionRuleRow>> GetPermissionRulesAsync() { var r = await DialogAsync("list_permission_rules").ConfigureAwait(false); return r == null ? null : PermissionRuleRow.Parse(r); }

        public async Task<List<HookRow>> GetHooksAsync() { var r = await DialogAsync("get_hooks_listing").ConfigureAwait(false); return r == null ? null : HookRow.Parse(r); }

        public async Task<MemoryEntry.Dialog> GetMemoryAsync() { var r = await DialogAsync("get_memory_dialog").ConfigureAwait(false); return r == null ? null : MemoryEntry.Parse(r); }

        public async Task<UsageInfo> GetUsageAsync() { var r = await DialogAsync("get_usage").ConfigureAwait(false); return r == null ? null : UsageInfo.Parse(r); }

        /// <summary>
        /// Output styles from the initialize answer (sent at start with <see cref="ClaudeLaunchOptions.EditNotesHook"/>),
        /// with any style set since. Null when not available.
        /// </summary>
        public async Task<OutputStyles> GetOutputStylesAsync()
        {
            await EnsureRunningAsync().ConfigureAwait(false);
            var init = _initialize;
            if (init == null) return null;
            var done = await Task.WhenAny(init, Task.Delay(TimeSpan.FromSeconds(20))).ConfigureAwait(false);
            if (done != init) return null;
            var styles = OutputStyles.Parse(await init.ConfigureAwait(false));
            if (styles != null && _outputStyleSet != null) styles.Current = _outputStyleSet;
            return styles;
        }

        /// <summary>
        /// Sets the output style for this project the way /config does: written to .claude/settings.local.json and
        /// applied to the running session (<c>update_settings</c>, verified with 2.1.318). It changes the system prompt,
        /// so the next request writes the prompt cache again. Throws <see cref="InvalidOperationException"/> when refused.
        /// </summary>
        public async Task<bool> SetOutputStyleAsync(string style)
        {
            await EnsureRunningAsync().ConfigureAwait(false);
            var r = await RequestAsync(new JObject
            {
                ["subtype"] = "update_settings",
                ["source"] = "localSettings",
                ["settings"] = new JObject { ["outputStyle"] = style },
            }, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            if (r == null) return false;
            _outputStyleSet = style;
            return true;
        }

        public Task<JObject> SetMcpServerEnabledAsync(string serverName, bool enabled)
        {
            lock (_mcpOff) { if (enabled) _mcpOff.Remove(serverName); else _mcpOff.Add(serverName); }
            return RequestAsync(McpToggle(serverName, enabled), TimeSpan.FromSeconds(30));
        }

        /// <summary>
        /// The MCP servers turned off in this conversation. <c>mcp_toggle</c> lasts as long as the process (2.1.329: a
        /// server turned off came back connected after a restart in place, `--live-mcp-restart`), so every new process
        /// gets them turned off again right after <c>initialize</c>.
        /// </summary>
        private readonly HashSet<string> _mcpOff = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The servers turned off in this conversation (<see cref="SetMcpServerEnabledAsync"/>).</summary>
        public IReadOnlyCollection<string> McpServersOff { get { lock (_mcpOff) return _mcpOff.ToList(); } }

        private static JObject McpToggle(string serverName, bool enabled) =>
            new JObject { ["subtype"] = "mcp_toggle", ["serverName"] = serverName, ["enabled"] = enabled };

        public Task<JObject> ReconnectMcpServerAsync(string serverName) =>
            RequestAsync(new JObject { ["subtype"] = "mcp_reconnect", ["serverName"] = serverName }, TimeSpan.FromSeconds(60));

        private void CompletePending(ClaudeEvent ev)
        {
            if (ev.RequestId == null || !_pending.TryRemove(ev.RequestId, out var tcs)) return;
            if (ev.IsError) tcs.TrySetException(new ControlRefusedException(ev.Text ?? "The CLI rejected the request.", ev.ErrorKind));
            else tcs.TrySetResult(ev.Payload ?? new JObject());
        }

        private void FailPending()
        {
            foreach (var id in _pending.Keys.ToList())
                if (_pending.TryRemove(id, out var tcs)) tcs.TrySetResult(null);
        }

        // The start under way, or the last one
        private Task _starting;
        private readonly object _startLock = new object();
        /// <summary>For tests: runs just before the process is launched.</summary>
        internal Action BeforeLaunch;

        /// <summary>
        /// Starts the process if needed, on another thread: launching claude.exe (over 300 MB) took 6 s each time on a PC where
        /// it is scanned first, and Visual Studio stood still for it (Phase 145). True for the caller whose call (re)started it.
        /// </summary>
        private async Task<bool> EnsureRunningAsync()
        {
            if (IsRunning) return false;
            Task starting;
            bool mine = false;
            lock (_startLock)
            {
                if (_starting == null || _starting.IsCompleted) { _starting = Task.Run(() => EnsureRunning()); mine = true; }
                starting = _starting;
            }
            await starting.ConfigureAwait(false);
            return mine;
        }

        /// <summary>Waits for a start under way, however it ends: what is asked meanwhile is for the process it gives.</summary>
        private async Task StartedAsync()
        {
            Task starting;
            lock (_startLock) starting = _starting;
            if (starting != null && !starting.IsCompleted) await Task.WhenAny(starting).ConfigureAwait(false);
        }

        /// <summary>Starts the process if needed; true when it was (re)started just now. Blocks: see <see cref="EnsureRunningAsync"/>.</summary>
        private bool EnsureRunning()
        {
            if (IsRunning) return false;
            // Relaunch into the same conversation so context (and cache) survive a crash or an interrupt.
            if (_parser?.SessionId != null)
            {
                Options.ResumeSessionId = _parser.SessionId;
                Options.ForkSession = false; // the fork already happened; relaunch into the forked session itself
            }
            Options.Model = CurrentModel == ModelChoice.Auto ? Options.Model : CurrentModel;
            Options.Effort = CurrentEffort == EffortChoice.Auto ? Options.Effort : CurrentEffort;
            Start();
            return true;
        }

        private async Task WriteLineAsync(string line)
        {
            var stdin = IsRunning ? _stdin : null;
            if (stdin == null) throw new InvalidOperationException("Claude process is not running.");
            RaiseRaw(RawLineDirection.Stdin, line);
            // Prompts, permission answers and MCP replies come from different threads; StreamWriter allows one write at a time.
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try { await stdin.WriteLineAsync(line).ConfigureAwait(false); }
            finally { _writeLock.Release(); }
        }

        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);

        private void ReadLoop(StreamReader reader, bool isError)
        {
            try
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    RaiseRaw(isError ? RawLineDirection.Stderr : RawLineDirection.Stdout, line);
                    if (isError)
                    {
                        if (!string.IsNullOrWhiteSpace(line)) Raise(new ClaudeEvent { Kind = ClaudeEventKind.Error, Text = line });
                        continue;
                    }
                    IReadOnlyList<ClaudeEvent> events;
                    try { events = _parser.Parse(line); }
                    catch (Exception ex) { events = new[] { new ClaudeEvent { Kind = ClaudeEventKind.Error, Text = "Parse error: " + ex.Message } }; }
                    foreach (var ev in events)
                    {
                        // Off the reader thread: a tool may wait for the UI thread, which may be waiting on us.
                        if (ev.Kind == ClaudeEventKind.McpMessage) { Task.Run(() => AnswerMcpAsync(ev)); continue; }
                        if (ev.Kind == ClaudeEventKind.HookCallback) { Task.Run(() => AnswerHookAsync(ev)); continue; }
                        if (ev.Kind == ClaudeEventKind.UnsupportedRequest) Task.Run(() => AnswerErrorAsync(ev.RequestId, ev.Text));
                        if (ev.Kind == ClaudeEventKind.TurnCompleted) { IsBusy = false; MarkNotesStranded(); }
                        if (ev.Kind == ClaudeEventKind.ControlResponse)
                        {
                            if (ev.RequestId != null) _modeSwitches.TryRemove(ev.RequestId, out _);
                            // Here, not where the answer is awaited: a list that comes right after must not be overtaken
                            if (ev.RequestId?.StartsWith(InitializeId, StringComparison.Ordinal) == true) Commands = CommandCatalog.Parse(ev.Payload) ?? Commands;
                            CompletePending(ev);
                        }
                        if (ev.Kind == ClaudeEventKind.CommandsChanged) Commands = CommandCatalog.Parse(ev.Payload) ?? Commands;
                        if (ev.Kind == ClaudeEventKind.ModeChanged)
                        {
                            if (!_modeSwitches.IsEmpty) continue;
                            if (ChoiceNames.FromCli(ev.Text) is PermissionModeChoice now) Options.PermissionMode = now; // a restart goes on in it
                        }
                        Raise(ev);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException) { }
        }

        public const string EditNotesCallbackId = "edit_notes";
        private const string InitializeId = "init-";

        /// <summary>
        /// The initialize control request with a PostToolUse hook on Edit and Write; the CLI then sends a
        /// <c>hook_callback</c> after each of those calls (verified with 2.1.318).
        /// </summary>
        public static JObject BuildInitialize(bool editNotesHook = true, bool personAnswers = false)
        {
            var request = new JObject { ["subtype"] = "initialize" };
            if (editNotesHook)
                request["hooks"] = new JObject
                {
                    ["PostToolUse"] = new JArray(new JObject { ["matcher"] = "Edit|Write", ["hookCallbackIds"] = new JArray(EditNotesCallbackId) }),
                };
            // Auto mode couldn't check a call (a gateway without its safety check): ask, where it was refused and the turn
            // ended as failed (Phase 141; from the Agent SDK's types, not probed). Only where a person answers: the chat.
            if (personAnswers) request["askWhenAutoModeCannotCheck"] = true;
            // Each background task has its own Stop in the chat: Stop ends the turn and leaves them running (Phase 142; without
            // this 2.1.358 kills background agents with it, though never background commands)
            if (personAnswers) request["perTaskStopAffordance"] = true;
            return new JObject { ["type"] = "control_request", ["request_id"] = InitializeId + Guid.NewGuid().ToString("N"), ["request"] = request };
        }

        private sealed class ToolNote
        {
            public string Note;
            public string FileName;
            public Func<bool> Applied;
            /// <summary>The turn ended before the PostToolUse hook ran for the call.</summary>
            public volatile bool Stranded;
            /// <summary>What the plain file check says (<see cref="AddNextPromptNote"/>), for when <see cref="Applied"/> says no: e.g. "not applied".</summary>
            public volatile string Fallback;
        }

        // Notes for the tool results of specific tool calls, by tool_use_id; added by the PostToolUse hook.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ToolNote> _toolNotes =
            new System.Collections.Concurrent.ConcurrentDictionary<string, ToolNote>();

        /// <summary>
        /// Adds <paramref name="note"/> to what Claude sees as the result of tool call <paramref name="toolUseId"/>
        /// (needs <see cref="ClaudeLaunchOptions.EditNotesHook"/>; Edit and Write only). Set it before answering the call's permission request.
        /// <para>
        /// Stop while the call runs: the CLI ends it as "stopped while running, may have changed the file" and runs no
        /// PostToolUse hook (seen with 2.1.322), even when the change was written. Then, if <paramref name="applied"/>
        /// says the file holds what was approved, the note goes to Claude with the next prompt instead
        /// (<see cref="TakeStrandedNotes"/>); without <paramref name="applied"/> it is dropped.
        /// </para>
        /// </summary>
        public void SetToolResultNote(string toolUseId, string note, string fileName = null, Func<bool> applied = null)
        {
            if (string.IsNullOrEmpty(toolUseId)) return;
            if (string.IsNullOrEmpty(note)) _toolNotes.TryRemove(toolUseId, out _);
            else _toolNotes[toolUseId] = new ToolNote { Note = note, FileName = fileName, Applied = applied };
        }

        /// <summary>The turn ended: notes still waiting for their hook will not get it from this turn.</summary>
        internal void MarkNotesStranded()
        {
            foreach (var n in _toolNotes.Values) n.Stranded = true;
        }

        /// <summary>
        /// Notes whose hook never ran because the turn was stopped, for changes that were written all the same: one
        /// text for the next prompt, or null. Each note is given once; a late hook (Claude Code 2.1.319 runs PostToolUse
        /// hooks for calls that finish after the turn was interrupted) takes it first.
        /// </summary>
        public string TakeStrandedNotes()
        {
            var parts = new List<string>();
            while (_nextPromptNotes.TryDequeue(out var extra)) parts.Add(extra);
            foreach (var kv in _toolNotes.ToArray())
            {
                if (!kv.Value.Stranded || !_toolNotes.TryRemove(kv.Key, out var n)) continue;
                bool applied;
                try { applied = n.Applied?.Invoke() == true; } catch (Exception) { applied = false; }
                if (!applied) { if (n.Fallback != null) parts.Add(n.Fallback); continue; }
                parts.Add($"About the stopped {(string.IsNullOrEmpty(n.FileName) ? "edit" : "edit of " + n.FileName)}: it was written before the stop, as the user reviewed it, not left undone. " + n.Note);
            }
            return parts.Count == 0 ? null : EditorNotePrefix + " " + string.Join("\n\n", parts);
        }

        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _nextPromptNotes = new System.Collections.Concurrent.ConcurrentQueue<string>();

        /// <summary>
        /// A note for Claude that goes ahead of the next prompt, with <see cref="TakeStrandedNotes"/> (e.g. whether an
        /// edit that Stop ended was written, <see cref="Context.StoppedEdit"/>). Skipped for a call that already has a
        /// reviewed-edit note: that one says more.
        /// </summary>
        public void AddNextPromptNote(string toolUseId, string note)
        {
            if (string.IsNullOrWhiteSpace(note)) return;
            // A reviewed-edit note for the same call says more when the reviewed edit was written; this one is kept
            // for when it was not (the reviewed note is then dropped, and Claude would hear nothing)
            if (!string.IsNullOrEmpty(toolUseId) && _toolNotes.TryGetValue(toolUseId, out var reviewed)) { reviewed.Fallback = note; return; }
            _nextPromptNotes.Enqueue(note);
        }

        /// <summary>Starts a text block the extension adds for Claude ahead of a prompt; history and titles leave such blocks out.</summary>
        public const string EditorNotePrefix = "[Note from the editor]";

        public static bool IsEditorNote(string text) => text != null && text.StartsWith(EditorNotePrefix, StringComparison.Ordinal);

        /// <summary>The hook's answer: the note as additionalContext, or nothing (the call goes on unchanged).</summary>
        public static JObject HookResponse(string note) =>
            string.IsNullOrEmpty(note) ? new JObject()
                : new JObject { ["hookSpecificOutput"] = new JObject { ["hookEventName"] = "PostToolUse", ["additionalContext"] = note } };

        private async Task AnswerHookAsync(ClaudeEvent ev)
        {
            string toolUseId = (string)ev.Payload?["tool_use_id"] ?? (string)ev.Payload?.SelectToken("input.tool_use_id");
            string note = null;
            if ((string)ev.Payload?["callback_id"] == EditNotesCallbackId && toolUseId != null && _toolNotes.TryRemove(toolUseId, out var n)) note = n.Note;
            var response = new JObject { ["subtype"] = "success", ["request_id"] = ev.RequestId, ["response"] = HookResponse(note) };
            try { await WriteLineAsync(new JObject { ["type"] = "control_response", ["response"] = response }.ToString(Formatting.None)).ConfigureAwait(false); }
            catch (InvalidOperationException) { }
            catch (IOException) { }
        }

        private async Task AnswerErrorAsync(string requestId, string error)
        {
            var response = new JObject { ["subtype"] = "error", ["request_id"] = requestId, ["error"] = error };
            try { await WriteLineAsync(new JObject { ["type"] = "control_response", ["response"] = response }.ToString(Formatting.None)).ConfigureAwait(false); }
            catch (InvalidOperationException) { }
            catch (IOException) { }
        }

        /// <summary>Hands an mcp_message to our server of that name and writes its JSON-RPC answer back.</summary>
        private async Task AnswerMcpAsync(ClaudeEvent ev)
        {
            JObject response;
            try
            {
                var server = Options.SdkMcpServers.FirstOrDefault(s => s.Name == ev.ServerName);
                response = server == null
                    ? new JObject { ["subtype"] = "error", ["request_id"] = ev.RequestId, ["error"] = "No MCP server named " + ev.ServerName }
                    : new JObject { ["subtype"] = "success", ["request_id"] = ev.RequestId, ["response"] = new JObject { ["mcp_response"] = await server.HandleAsync(ev.Payload).ConfigureAwait(false) } };
            }
            catch (Exception ex)
            {
                response = new JObject { ["subtype"] = "error", ["request_id"] = ev.RequestId, ["error"] = ex.Message };
            }
            try { await WriteLineAsync(new JObject { ["type"] = "control_response", ["response"] = response }.ToString(Formatting.None)).ConfigureAwait(false); }
            catch (InvalidOperationException) { } // the process exited meanwhile
            catch (IOException) { }
        }

        private void Raise(ClaudeEvent ev)
        {
            try { EventReceived?.Invoke(this, ev); }
            catch (Exception ex) { Debug.WriteLine("ClaudeSession handler failed: " + ex); }
        }

        private void RaiseRaw(RawLineDirection direction, string line)
        {
            var handler = RawLine;
            if (handler == null) return;
            try { handler(this, new RawLineEventArgs(direction, line)); }
            catch (Exception ex) { Debug.WriteLine("ClaudeSession raw handler failed: " + ex); }
        }

        private static int SafeExitCode(Process p) { try { return p.ExitCode; } catch { return -1; } }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                var p = _process;
                _process = null;
                try
                {
                    if (Runs(p))
                    {
                        _stdin?.Close(); // CLI exits cleanly on EOF
                        if (!p.WaitForExit(2000)) p.Kill();
                    }
                }
                catch { }
                p?.Dispose();
            }
        }
    }

    /// <summary>Claude Code answered a control request with an error.</summary>
    public sealed class ControlRefusedException : InvalidOperationException
    {
        /// <summary><see cref="Code"/> when Claude Code couldn't reach the API to check a model; the next try may work.</summary>
        public const string CheckUnreachable = "check_unreachable";

        public ControlRefusedException(string message, string code) : base(message) { Code = code; }
        /// <summary>The answer's <c>error_code</c>; null when it has none.</summary>
        public string Code { get; }
    }

    public enum RawLineDirection { Stdin, Stdout, Stderr }

    public sealed class RawLineEventArgs : EventArgs
    {
        public RawLineEventArgs(RawLineDirection direction, string line) { Direction = direction; Line = line; }
        public RawLineDirection Direction { get; }
        public string Line { get; }
    }
}
