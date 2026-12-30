<#
.SYNOPSIS
    Starts Visual Studio with the Release VSIX in it, opens the chat, and checks that the package loaded cleanly.
.DESCRIPTION
    1. Builds Release (build.ps1 -NoTests) unless -NoBuild.
    2. Installs src/ClaudeVS/bin/Release/ClaudeVS.vsix into its own hive (-RootSuffix, ClaudeSmoke by default), so the
       Exp hive F5 uses is left alone. The hive is made on the first run; the extension is uninstalled and installed
       again each run, so the instance runs this build.
    3. Copies tests/ui-smoke/sample to a temp folder and puts it under git.
    4. Starts `devenv /rootsuffix <suffix> /log` on it (the first start of a new hive closes by itself after setting it
       up: then it starts once more), opens View.ClaudeCode through DTE, and closes Visual Studio.
    5. Reads ActivityLog: ClaudeVS's package must have begun and ended its load, and no error entry may name ClaudeVS.
    Exits 0 on PASS, 1 on FAIL. Needs Visual Studio 2026 with the VS SDK. It takes the screen while it runs: Visual
    Studio's window comes to the front.
.PARAMETER NoBuild
    Use the VSIX already built.
.PARAMETER Keep
    Leave the instance open at the end (for a look); prints its process id.
.PARAMETER Ui
    Instead of opening the chat through DTE, run the UI tests (tests/ClaudeVS.UiTests, built with Release) against the
    instance: they open it through the View menu, check the menus and Options, and hold a conversation with Haiku
    (a few cents). Their screenshots of failures go to the sample's temp folder.
.PARAMETER Steps
    With -Ui: which steps, comma-separated (window, conversation, selection, references, setup, themes, answers, code, tools, find, responsive). All by default.
    `limit`, only when named and then first, checks the daily limit's question after a restart: it needs an earlier run on the same day.
    `routing`, only when named, checks Auto routing: two of its turns go to Opus and two to Sonnet (about $0.20).
    `shots`, only when named, makes the pictures for README and the Marketplace, with the sample under C:\Users\Public,
    as they are published and show its path.
.EXAMPLE
    pwsh tests/ui-smoke/ui-smoke.ps1
.EXAMPLE
    pwsh tests/ui-smoke/ui-smoke.ps1 -Ui
#>
param(
    [switch]$NoBuild,
    [switch]$Keep,
    [switch]$Ui,
    [string]$Steps = 'window,conversation,selection,references,setup,themes,answers,code,tools,find,responsive',
    [string]$RootSuffix = 'ClaudeSmoke'
)

$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$packageGuid = 'a5234be0-66c2-40a1-9e7f-ca291c8100e0'
$extensionId = "ClaudeVS.$packageGuid"

function Write-Step([string]$text) { Write-Host "== $text" }
function Stop-Smoke([string]$why) { Write-Host "FAIL: $why"; exit 1 }

# --- Visual Studio and its tools
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { Stop-Smoke 'vswhere not found: install Visual Studio 2026' }
$vsPath = & $vswhere -latest -version '[18.0,19.0)' -property installationPath
$instanceId = & $vswhere -latest -version '[18.0,19.0)' -property instanceId
if (-not $vsPath) { Stop-Smoke 'Visual Studio 2026 (18.x) not found' }
$ide = Join-Path $vsPath 'Common7\IDE'
$createExp = Join-Path $vsPath 'VSSDK\VisualStudioIntegration\Tools\Bin\CreateExpInstance.exe'
$hive = "18.0_$instanceId"
Write-Host "Visual Studio: $vsPath ($hive$RootSuffix)"

# --- build
if (-not $NoBuild) {
    Write-Step 'Release build'
    & (Join-Path $repo 'build.ps1') -NoTests
    if ($LASTEXITCODE -ne 0) { Stop-Smoke "build failed ($LASTEXITCODE)" }
}
$vsix = Join-Path $repo 'src\ClaudeVS\bin\Release\ClaudeVS.vsix'
if (-not (Test-Path $vsix)) { Stop-Smoke "no VSIX at $vsix" }

# --- the hive and the extension in it
if (-not (Test-Path (Join-Path $env:LOCALAPPDATA "Microsoft\VisualStudio\$hive$RootSuffix"))) {
    Write-Step "Making the $RootSuffix hive"
    & $createExp /Reset "/VSInstance=$hive" "/RootSuffix=$RootSuffix" | Out-Null
}

function Invoke-VsixInstaller([string]$arguments) {
    $log = Join-Path $env:TEMP "claude-ui-smoke-vsix-$([guid]::NewGuid().ToString('N')).log"
    # Each path quoted: the user folder may have a space in it, which VSIXInstaller rejects with 2001.
    $p = Start-Process (Join-Path $ide 'VSIXInstaller.exe') -Wait -PassThru `
        -ArgumentList "/rootSuffix:$RootSuffix /quiet `"/logFile:$log`" $arguments"
    return @{ Code = $p.ExitCode; Log = $log }
}

# An instance left open in this hive (-Keep, or a failed run) would hold the extension's files: close it. Only
# devenv started with this suffix; the Visual Studio you work in is left alone.
$left = @(Get-CimInstance Win32_Process -Filter "name='devenv.exe'" |
    Where-Object { $_.CommandLine -match "/rootsuffix\s+$RootSuffix(\s|$)" })
foreach ($old in $left) {
    Write-Host "  closing the instance left open ($($old.ProcessId))"
    Stop-Process -Id $old.ProcessId -Force
    Wait-Process -Id $old.ProcessId -Timeout 30 -ErrorAction SilentlyContinue
}

Write-Step 'Installing the VSIX'
$r = Invoke-VsixInstaller "/uninstall:$extensionId"
# 0 = uninstalled; 1002 = it wasn't installed.
if ($r.Code -ne 0 -and $r.Code -ne 1002) { Write-Host "  (uninstall exit $($r.Code), going on)" }
$r = Invoke-VsixInstaller "`"$vsix`""
if ($r.Code -ne 0) {
    if (Test-Path $r.Log) { Get-Content $r.Log -Tail 10 }
    Stop-Smoke "VSIXInstaller exit $($r.Code)"
}
# Without this, the hive's configuration cache can still point at the folder the uninstall removed, and the package
# fails with "Could not load file or assembly ...\<old folder>\ClaudeVS.dll".
$p = Start-Process (Join-Path $ide 'devenv.exe') -Wait -PassThru -ArgumentList "/rootsuffix $RootSuffix /updateconfiguration"
if ($p.ExitCode -ne 0) { Stop-Smoke "devenv /updateconfiguration exit $($p.ExitCode)" }

# --- the sample solution, under git
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$work = Join-Path $env:TEMP "claude-ui-smoke\$stamp"
# The pictures are published, and commands show the sample's full path (an agent puts `cd "<folder>" &&` before its own):
# a folder without the Windows account's name in it. The chat shows its last part, so that is "Sample".
if (($Steps -split ',').Trim() -contains 'shots') { $work = Join-Path $env:PUBLIC "claude-ui-smoke\$stamp\Sample" }
New-Item -ItemType Directory $work -Force | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'sample\*') $work -Recurse
Remove-Item (Join-Path $work 'Sample\bin'), (Join-Path $work 'Sample\obj') -Recurse -Force -ErrorAction SilentlyContinue
# git.exe by name: a stray file called "git" (no extension) in a folder on PATH is found first by PowerShell, runs
# as nothing, and the sample would silently not be under git.
$git = (Get-Command git.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (-not $git) { Stop-Smoke 'git.exe not found on PATH' }
& $git -C $work init -q
& $git -C $work -c user.name=ui-smoke -c user.email=ui-smoke@example.invalid -c core.autocrlf=false add -A
& $git -C $work -c user.name=ui-smoke -c user.email=ui-smoke@example.invalid commit -qm 'Sample'
if (-not (Test-Path (Join-Path $work '.git'))) { Stop-Smoke "the sample isn't under git ($git -C $work init)" }
$solution = Join-Path $work 'Sample.sln'
Write-Host "Sample: $solution"

# --- DTE through the running object table (works in Windows PowerShell and pwsh)
if (-not ('UiSmokeRot' -as [type])) {
    Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices; using System.Runtime.InteropServices.ComTypes;
public static class UiSmokeRot {
    [DllImport("ole32.dll")] static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable table);
    [DllImport("ole32.dll")] static extern int CreateBindCtx(int reserved, out IBindCtx context);
    public static object Find(string name) {
        IRunningObjectTable rot; GetRunningObjectTable(0, out rot);
        IEnumMoniker monikers; rot.EnumRunning(out monikers);
        IBindCtx context; CreateBindCtx(0, out context);
        var one = new IMoniker[1];
        while (monikers.Next(1, one, IntPtr.Zero) == 0) {
            string display; one[0].GetDisplayName(context, null, out display);
            if (display == name) { object found; rot.GetObject(one[0], out found); return found; }
        }
        return null;
    }
}
'@
}

function Start-Instance([string]$activityLog) {
    $p = Start-Process (Join-Path $ide 'devenv.exe') -PassThru `
        -ArgumentList "/rootsuffix $RootSuffix /log `"$activityLog`" `"$solution`""
    $deadline = (Get-Date).AddMinutes(3)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 2
        $p.Refresh()
        if ($p.HasExited) { return @{ Process = $p; Exited = $true } }
        if ($p.MainWindowTitle -like 'Sample - *') {
            $dte = [UiSmokeRot]::Find("!VisualStudio.DTE.18.0:$($p.Id)")
            if ($dte -and $dte.Solution.IsOpen) { return @{ Process = $p; Dte = $dte } }
        }
    }
    Stop-Smoke "Visual Studio didn't open the sample within 3 minutes (process $($p.Id) left running)"
}

$activityLog = Join-Path $work 'ActivityLog.xml'
Write-Step 'Starting Visual Studio'
$started = Get-Date
$vs = Start-Instance $activityLog
if ($vs.Exited) {
    # A new hive's first start sets the hive up and closes (exit 0) before any window: start it again.
    Write-Host "  first start set up the hive and closed (exit $($vs.Process.ExitCode)); starting again"
    $vs = Start-Instance $activityLog
    if ($vs.Exited) { Stop-Smoke "Visual Studio closed by itself (exit $($vs.Process.ExitCode))" }
}
Write-Host "  open after $([int]((Get-Date) - $started).TotalSeconds) s, process $($vs.Process.Id)"

$uiExit = 0
if ($Ui) {
    # The UI tests open the chat themselves, through View → Other Windows → Claude Code.
    $uiTests = Join-Path $repo 'tests\ClaudeVS.UiTests\bin\Release\ClaudeVS.UiTests.exe'
    if (-not (Test-Path $uiTests)) { Stop-Smoke "no UI tests at ${uiTests}: build Release first" }
    Write-Step "UI tests ($Steps)"
    & $uiTests --pid $vs.Process.Id --out $work --steps $Steps
    $uiExit = $LASTEXITCODE
}
else {
Write-Step 'Opening the chat (View.ClaudeCode)'
# Just after the window shows, Visual Studio is still loading: the command fails (E_FAIL) or the call is rejected
# (RPC_E_CALL_REJECTED) until it is ready. Try again for a minute.
$lastError = ''
$asked = $false
$deadline = (Get-Date).AddSeconds(60)
while (-not $asked -and (Get-Date) -lt $deadline) {
    try { $vs.Dte.ExecuteCommand('View.ClaudeCode'); $asked = $true }
    catch { $lastError = $_.Exception.Message; Start-Sleep -Seconds 2 }
}
if (-not $asked) { Stop-Smoke "View.ClaudeCode failed for 60 s ($lastError)" }

# The chat is there when UI Automation finds its input box, named "Message to Claude" for screen readers.
# (DTE's window list comes back empty through late-bound COM, so it can't tell.)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$main = [System.Windows.Automation.AutomationElement]::FromHandle($vs.Process.MainWindowHandle)
$byName = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::NameProperty, 'Message to Claude')
$promptBox = $null
$deadline = (Get-Date).AddSeconds(30)
while (-not $promptBox -and (Get-Date) -lt $deadline) {
    $promptBox = $main.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $byName)
    if (-not $promptBox) { Start-Sleep -Seconds 1 }
}
if (-not $promptBox) { Stop-Smoke 'the chat''s input box ("Message to Claude") not found 30 s after View.ClaudeCode' }
Write-Host '  the chat is open: its input box is there'
}

if ($Keep) {
    Write-Host "Left open: process $($vs.Process.Id). The ActivityLog is written when it closes: $activityLog"
    exit 0
}

Write-Step 'Closing Visual Studio'
$vs.Dte.Quit()
if (-not $vs.Process.WaitForExit(60000)) { Stop-Smoke "Visual Studio didn't close within 60 s (process $($vs.Process.Id))" }

# --- what ActivityLog says
Write-Step 'Reading ActivityLog'
if (-not (Test-Path $activityLog)) { Stop-Smoke "no ActivityLog at $activityLog" }
[xml]$log = Get-Content $activityLog -Raw
$entries = @($log.activity.entry)
$ours = $entries | Where-Object { $_.guid -match $packageGuid -or "$($_.description) $($_.path) $($_.source)" -match 'ClaudeVS' }
$began = @($ours | Where-Object { $_.description -like 'Begin package load*' }).Count -gt 0
$ended = @($ours | Where-Object { $_.description -like 'End package load*' }).Count -gt 0
$errors = @($ours | Where-Object { $_.type -eq 'Error' -or $_.type -eq 'Warning' })
foreach ($e in $errors) { Write-Host "  $($e.type) | $($e.source) | $($e.description) $($e.hr) $($e.errorinfo)" }
if (-not $began) { Stop-Smoke 'ActivityLog has no "Begin package load" for ClaudeVS' }
if (-not $ended) { Stop-Smoke 'ClaudeVS began loading but never ended: see the entries above' }
if (@($errors | Where-Object { $_.type -eq 'Error' }).Count -gt 0) { Stop-Smoke 'ActivityLog has errors for ClaudeVS' }
if ($uiExit -ne 0) { Stop-Smoke "the package loaded cleanly, but the UI tests failed (exit $uiExit): see above; screenshots in $work" }

Write-Host "PASS: ClaudeVS loaded and its chat opened$(if ($Ui) { ', and the UI tests passed' }), in $([int]((Get-Date) - $started).TotalSeconds) s ($($entries.Count) log entries, $($errors.Count) warnings for ClaudeVS)"
exit 0
