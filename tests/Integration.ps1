param([switch]$SkipBuild, [switch]$CoreOnly, [switch]$UpdatePreview, [switch]$Offline)
$ErrorActionPreference = 'Stop'
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$aiRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$aiExe = Join-Path $aiRoot 'release\AI切换台.exe'
$aiOutput = Join-Path $PSScriptRoot ('output\' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss-fff'))
[void][System.IO.Directory]::CreateDirectory($aiOutput)
$aiData = Join-Path $aiOutput 'data'
[void][System.IO.Directory]::CreateDirectory($aiData)

$aiAuditArguments = @(if ($Offline) { '-p:NuGetAudit=false' })
if (-not $SkipBuild) {
    & dotnet publish (Join-Path $aiRoot 'src\AISwitcher.csproj') -c Release -o (Join-Path $aiRoot 'release') --nologo -warnaserror @aiAuditArguments
    if ($LASTEXITCODE -ne 0) { throw 'Main build failed' }
}
& dotnet build (Join-Path $PSScriptRoot 'Fixture\Fixture.csproj') -c Release --nologo -warnaserror @aiAuditArguments
if ($LASTEXITCODE -ne 0) { throw 'Fixture build failed' }
$aiFixtureDirectory = Join-Path $PSScriptRoot 'Fixture\bin\Release\net9.0-windows'
$aiFixture = Join-Path $aiFixtureDirectory 'AISwitcherFixtureAI.exe'
$aiWorkFixture = Join-Path $aiFixtureDirectory 'AISwitcherFixtureWork.exe'

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SwitcherTestNative {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X,Y; public POINT(int x,int y) { X=x;Y=y; } }
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr h, int c);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(uint p);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h,IntPtr a,int x,int y,int w,int z,uint f);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h,uint f);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f,uint x,uint y,uint d,UIntPtr e);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,int m,IntPtr w,IntPtr l);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c,string t);
    [DllImport("user32.dll")] public static extern void keybd_event(byte k,byte s,uint f,UIntPtr e);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h,int a,out RECT r,int s);
    public static RECT Frame(IntPtr h) { RECT r; DwmGetWindowAttribute(h,9,out r,16); return r; }
}
'@
[void][SwitcherTestNative]::SetThreadDpiAwarenessContext([IntPtr]::new(-4))

function Wait-Until([scriptblock]$Condition, [string]$Description, [int]$Seconds = 15) {
    $aiDeadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        if (& $Condition) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $aiDeadline)
    throw "Timeout: $Description"
}
function Read-State {
    try { Get-Content -LiteralPath (Join-Path $aiData 'state.json') -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $null }
}
function Assert-That([bool]$Condition, [string]$Description) {
    if (-not $Condition) { throw "FAIL: $Description" }
    $script:aiChecks.Add($Description)
    Write-Output "PASS: $Description"
}
function Test-Frame([long]$Handle, $Area) {
    $aiRect = [SwitcherTestNative]::Frame([IntPtr]$Handle)
    return [Math]::Abs($aiRect.Left-$Area.X) -lt 12 -and [Math]::Abs($aiRect.Top-$Area.Y) -lt 12 -and [Math]::Abs(($aiRect.Right-$aiRect.Left)-$Area.Width) -lt 12 -and [Math]::Abs(($aiRect.Bottom-$aiRect.Top)-$Area.Height) -lt 12
}
function Invoke-Command([string]$Name) {
    $aiBefore = (Read-State).CompletedCommands
    $aiArgs = @('--data-dir', ('"' + $aiData + '"'), '--command', $Name)
    $aiCommandProcess = Start-Process -FilePath $aiExe -ArgumentList $aiArgs -WindowStyle Hidden -Wait -PassThru
    if ($aiCommandProcess.ExitCode -ne 0) { throw "Command failed: $Name" }
    if ($Name -notin @('show','hide','exit','settings')) {
        Wait-Until { $aiState = Read-State; $aiState -and -not $aiState.Busy -and $aiState.CompletedCommands -gt $aiBefore } "command $Name"
    }
}
function Send-Keys([byte[]]$Keys) {
    foreach ($aiKey in $Keys) { [SwitcherTestNative]::keybd_event($aiKey,0,0,[UIntPtr]::Zero) }
    Start-Sleep -Milliseconds 80
    for ($aiI = $Keys.Count-1; $aiI -ge 0; $aiI--) { [SwitcherTestNative]::keybd_event($Keys[$aiI],0,2,[UIntPtr]::Zero) }
}
function Focus-Fixture([long]$Handle) {
    # Only the dedicated fixture is temporarily raised above any pinned user window.
    [void][SwitcherTestNative]::SetWindowPos([IntPtr]$Handle,[IntPtr]::new(-1),0,0,0,0,0x13)
    Start-Sleep -Milliseconds 150
    $aiFrame=[SwitcherTestNative]::Frame([IntPtr]$Handle)
    $aiPoint=[SwitcherTestNative+POINT]::new($aiFrame.Left+100,$aiFrame.Top+15)
    $aiRootWindow=[SwitcherTestNative]::GetAncestor([SwitcherTestNative]::WindowFromPoint($aiPoint),2)
    if ($aiRootWindow.ToInt64() -ne $Handle) {
        $aiHitPid=[uint32]0; [void][SwitcherTestNative]::GetWindowThreadProcessId($aiRootWindow,[ref]$aiHitPid)
        $aiHitName=if($aiHitPid){(Get-Process -Id $aiHitPid -ErrorAction SilentlyContinue).ProcessName}else{'none'}
        throw "Refusing to click outside fixture. Expected=$Handle Actual=$($aiRootWindow.ToInt64()) Process=$aiHitName Point=$($aiPoint.X),$($aiPoint.Y)"
    }
    [void][SwitcherTestNative]::SetCursorPos($aiPoint.X,$aiPoint.Y)
    [SwitcherTestNative]::mouse_event(0x02,0,0,0,[UIntPtr]::Zero)
    [SwitcherTestNative]::mouse_event(0x04,0,0,0,[UIntPtr]::Zero)
    Start-Sleep -Milliseconds 150
    if ([SwitcherTestNative]::GetForegroundWindow().ToInt64() -ne $Handle) {
        # An outside click may first dismiss a popup before the target activates.
        [SwitcherTestNative]::mouse_event(0x02,0,0,0,[UIntPtr]::Zero)
        [SwitcherTestNative]::mouse_event(0x04,0,0,0,[UIntPtr]::Zero)
    }
    Wait-Until { [SwitcherTestNative]::GetForegroundWindow().ToInt64() -eq $Handle } 'focus fixture by title-bar click'
    [void][SwitcherTestNative]::SetWindowPos([IntPtr]$Handle,[IntPtr]::new(-2),0,0,0,0,0x13)
}
function Invoke-Hotkey([byte[]]$Keys, [string]$Description) {
    $aiBefore = (Read-State).CompletedCommands
    Send-Keys $Keys
    Wait-Until { $aiState = Read-State; -not $aiState.Busy -and $aiState.CompletedCommands -gt $aiBefore } $Description
}
function Write-Json([string]$File, $Value) {
    [System.IO.File]::WriteAllText($File, ($Value | ConvertTo-Json -Depth 8), $OutputEncoding)
}
function Diagnose([string]$File) {
    $aiDiagnosis = Start-Process -FilePath $aiExe -ArgumentList @('--data-dir', ('"' + $aiData + '"'), '--diagnose', ('"' + $File + '"')) -WindowStyle Hidden -Wait -PassThru
    if ($aiDiagnosis.ExitCode -ne 0) { throw 'Diagnostic failed' }
    Get-Content -LiteralPath $File -Raw -Encoding UTF8 | ConvertFrom-Json
}

$aiChecks = [System.Collections.Generic.List[string]]::new()
$aiOriginalForeground = [SwitcherTestNative]::GetForegroundWindow()
$aiOriginalCursor = [SwitcherTestNative+POINT]::new(0,0)
[void][SwitcherTestNative]::GetCursorPos([ref]$aiOriginalCursor)
$aiAppProcess = $null; $aiFixtureProcess = $null; $aiWorkProcess = $null
try {
    $aiProfilesOutput = Join-Path $aiOutput 'profiles.json'
    $aiProfileCheck = Start-Process -FilePath $aiFixture -ArgumentList @('profiles', ('"' + $aiProfilesOutput + '"')) -WindowStyle Hidden -Wait -PassThru
    $aiProfileResults = Get-Content -LiteralPath $aiProfilesOutput -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($aiResult in $aiProfileResults) { Assert-That $aiResult.Passed $aiResult.Description }
    if ($aiProfileCheck.ExitCode -ne 0) { throw 'Window identity checks failed' }

    $aiCoreResultPath = Join-Path $aiOutput 'core.json'
    $aiCoreData = Join-Path $aiOutput 'core-data'
    $aiCoreArgs = @('core', ('"' + $aiCoreResultPath + '"'), ('"' + $aiCoreData + '"'))
    if ($UpdatePreview) {
        $aiCoreArgs += ('"' + (Join-Path $aiRoot 'release\toolbar-preview.png') + '"')
        $aiCoreArgs += ('"' + (Join-Path $aiRoot 'release\spotlight-preview.png') + '"')
        $aiCoreArgs += ('"' + (Join-Path $aiRoot 'release\toolbar-dark-preview.png') + '"')
    }
    $aiCoreCheck = Start-Process -FilePath $aiFixture -ArgumentList $aiCoreArgs -WindowStyle Hidden -Wait -PassThru
    if (-not (Test-Path -LiteralPath $aiCoreResultPath)) { throw "Core fixture did not produce results (exit code $($aiCoreCheck.ExitCode))." }
    foreach ($aiResult in (Get-Content -LiteralPath $aiCoreResultPath -Raw -Encoding UTF8 | ConvertFrom-Json)) {
        Assert-That $aiResult.Passed $aiResult.Description
    }
    if ($aiCoreCheck.ExitCode -ne 0) { throw 'Core checks failed' }
    $aiVersion = (Get-Item -LiteralPath $aiExe).VersionInfo.ProductVersion
    Assert-That ($aiVersion -eq '2.0.0') 'Release executable reports product version 2.0.0'
    if ($CoreOnly) {
        Write-Output "CORE PASSED: $($aiChecks.Count) checks. $aiOutput"
        return
    }
    if ([SwitcherTestNative]::FindWindow('Shell_TrayWnd', $null) -eq [IntPtr]::Zero) {
        throw "Core checks passed ($($aiChecks.Count)). Desktop checks require the interactive Windows Explorer desktop (Shell_TrayWnd is unavailable)."
    }

    $aiBaseline = Diagnose (Join-Path $aiOutput 'before.json')
    $aiSettingsFile = Join-Path $aiData 'settings.json'
    $aiIds = @('antigravity','codex','muse','claude','deepseek')
    $aiLegacyMonitor = ($aiBaseline.Monitors | Where-Object Primary).Device
    $aiLegacyApps = @(
        @{Id='chatgpt'; ProcessName='ChatGPT'; AppUserModelId='OpenAI.Codex_2p2nqsd0c76g0!App'},
        @{Id='claude'; ProcessName='Claude'; AppUserModelId='Claude_pzs8sxrjxfjjc!Claude'},
        @{Id='workbuddy'; ProcessName='WorkBuddy'},
        @{Id='deepseek'; ProcessName='DeepSeek Harness'}
    )
    Write-Json $aiSettingsFile @{Version=1; MonitorDevice=$aiLegacyMonitor; AiHeightPercent=60; UseShiftModifier=$true; EnableMacroKeys=$true; Apps=$aiLegacyApps}
    $aiAppProcess = Start-Process -FilePath $aiExe -ArgumentList @('--data-dir', ('"' + $aiData + '"')) -WindowStyle Hidden -PassThru
    Wait-Until { (Get-Content -LiteralPath $aiSettingsFile -Raw -Encoding UTF8 | ConvertFrom-Json).Version -eq 2 } 'migrate legacy settings'
    $aiUpgraded = Get-Content -LiteralPath $aiSettingsFile -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-That ($aiUpgraded.Version -eq 2 -and ($aiUpgraded.Apps.Id -join ',') -eq ($aiIds -join ',')) 'Migrates the four legacy slots to the five current slots'
    Assert-That ($aiUpgraded.MonitorDevice -eq $aiLegacyMonitor -and $aiUpgraded.AiHeightPercent -eq 60 -and $aiUpgraded.UseShiftModifier -and $aiUpgraded.EnableMacroKeys) 'Preserves display, height and shortcut preferences'
    Assert-That ($aiUpgraded.Apps[3].AppUserModelId -eq 'electron.app.Claude' -and $aiUpgraded.Apps[3].Executable -eq '') 'Replaces the obsolete packaged Claude launch target'
    Invoke-Command 'exit'
    if (-not $aiAppProcess.WaitForExit(5000)) { throw 'Migration instance did not exit' }

    Copy-Item -LiteralPath $aiFixture -Destination $aiWorkFixture -Force
    $aiReady = Join-Path $aiOutput 'fixtures.json'
    $aiWorkReady = Join-Path $aiOutput 'work.json'
    $aiFixtureProcess = Start-Process -FilePath $aiFixture -ArgumentList @('ai', ('"' + $aiReady + '"')) -WindowStyle Hidden -PassThru
    $aiWorkProcess = Start-Process -FilePath $aiWorkFixture -ArgumentList @('work', ('"' + $aiWorkReady + '"')) -WindowStyle Hidden -PassThru
    Wait-Until { (Test-Path -LiteralPath $aiReady) -and (Test-Path -LiteralPath $aiWorkReady) } 'fixture windows'
    $aiFixtures = @(Get-Content -LiteralPath $aiReady -Raw -Encoding UTF8 | ConvertFrom-Json)
    $aiWork = @(Get-Content -LiteralPath $aiWorkReady -Raw -Encoding UTF8 | ConvertFrom-Json)[0]
    foreach ($aiFixtureWindow in $aiFixtures) { [void][SwitcherTestNative]::ShowWindowAsync([IntPtr]$aiFixtureWindow.Handle,5) }
    [void][SwitcherTestNative]::ShowWindowAsync([IntPtr]$aiWork.Handle,5)
    $aiNames = @('Antigravity','ChatGPT','Muse','Claude','DeepSeek')
    $aiProfiles = for ($aiI=0; $aiI -lt $aiIds.Count; $aiI++) { @{ Id=$aiIds[$aiI]; Name=$aiNames[$aiI]; ProcessName='AISwitcherFixtureAI'; Executable=$aiFixture; AppUserModelId=''; PreferredTitle=$aiFixtures[$aiI].Text } }
    Write-Json $aiSettingsFile @{Version=2; AiHeightPercent=50; MonitorDevice=''; UseShiftModifier=$false; EnableMacroKeys=$true; ThemeMode='light'; Apps=$aiProfiles}
    $aiAppProcess = Start-Process -FilePath $aiExe -ArgumentList @('--data-dir', ('"' + $aiData + '"')) -WindowStyle Hidden -PassThru
    Wait-Until { $aiS=Read-State; $aiS.ProcessId -eq $aiAppProcess.Id -and $aiS.ReservationVerified } 'appbar work-area reservation'
    $aiState = Read-State
    $aiBeforeMonitor = $aiBaseline.Monitors | Where-Object Device -eq $aiState.Monitor
    Assert-That ($aiState.MonitorBounds.Height -gt $aiState.MonitorBounds.Width) 'Chooses portrait secondary monitor'
    Assert-That ($aiState.SystemWorkArea.Height -eq $aiBeforeMonitor.WorkArea.Height - $aiState.BarBounds.Height) 'Reserves only the toolbar height above the taskbar'
    Assert-That ($aiState.AiArea.Y + $aiState.AiArea.Height -eq $aiState.BarBounds.Y) 'AI area ends above the toolbar'
    Assert-That ($aiState.HotkeyFailures.Count -eq 0) 'Nine numbered Ctrl+Alt shortcuts, Ctrl+Alt+H and nine macro keys register'
    $aiDuring = Diagnose (Join-Path $aiOutput 'during.json')
    $aiPrimaryBefore = $aiBaseline.Monitors | Where-Object Primary
    $aiPrimaryDuring = $aiDuring.Monitors | Where-Object Primary
    Assert-That (($aiPrimaryBefore.WorkArea | ConvertTo-Json -Compress) -eq ($aiPrimaryDuring.WorkArea | ConvertTo-Json -Compress)) 'Primary monitor work area stays unchanged'
    for ($aiMenuRepeat=0; $aiMenuRepeat -lt 3; $aiMenuRepeat++) {
        Invoke-Command 'settings'
        Start-Sleep -Milliseconds 180
        Send-Keys ([byte[]]@(0x1B))
        Start-Sleep -Milliseconds 180
    }
    Assert-That (-not $aiAppProcess.HasExited) 'Repeatedly opening and closing Settings keeps the app alive'
    Wait-Until { $aiS=Read-State; @($aiS.Windows | Where-Object Activity -eq 'Idle').Count -eq $aiIds.Count } 'idle activity readings'
    $aiS=Read-State
    Assert-That ($aiS.Theme -eq 'light' -and @($aiS.Windows | Where-Object HasProductIcon).Count -eq $aiIds.Count) 'Light theme loads all five product icons'
    Assert-That ($aiS.AnimationTicks -eq 0) 'Open idle windows do not trigger breathing animations'

    [void][SwitcherTestNative]::PostMessage([IntPtr]$aiFixtures[0].Handle,0x8108,[IntPtr]::new(1),[IntPtr]::Zero)
    Wait-Until { $aiS=Read-State; $aiS.Windows[0].Activity -eq 'Working' -and $aiS.AnimationTicks -gt 3 } 'real stop-control activity and animation'
    Assert-That ($true) 'An enabled generation-stop control starts the breathing light'
    $aiAnimationBefore=(Read-State).AnimationTicks
    Wait-Until { (Read-State).AnimationTicks -gt $aiAnimationBefore + 8 } 'animation advances across frames'
    Assert-That ($true) 'The breathing animation advances continuously while work is active'

    [void][SwitcherTestNative]::PostMessage([IntPtr]$aiFixtures[1].Handle,0x8108,[IntPtr]::new(1),[IntPtr]::Zero)
    Wait-Until { (Read-State).Windows[1].Activity -eq 'Working' } 'second background work indicator'
    Assert-That ((Read-State).Windows[0].Activity -eq 'Working') 'Multiple AI applications can breathe independently'

    [void][SwitcherTestNative]::PostMessage([IntPtr]$aiFixtures[0].Handle,0x8108,[IntPtr]::new(2),[IntPtr]::Zero)
    Wait-Until { (Read-State).Windows[0].Activity -eq 'Waiting' } 'permission-wait indicator'
    Assert-That ((Read-State).Windows[0].Caption -eq '待确认') 'A pending approval shows its special caption'
    Assert-That ((Read-State).Windows[1].Caption -match '^工作中 (0:\d\d|\d+m\d\ds)$') 'Background generation displays an elapsed timer'

    [void][SwitcherTestNative]::PostMessage([IntPtr]$aiFixtures[1].Handle,0x8108,[IntPtr]::new(0),[IntPtr]::Zero)
    Wait-Until { $aiS=Read-State; $aiS.Windows[1].Activity -eq 'CompletedUnread' -and $aiS.PendingCount -eq 2 } 'background unread completion and pending badge'
    Invoke-Command 'pending'
    Assert-That ((Read-State).CurrentApp -eq 'antigravity' -and (Read-State).Windows[1].Activity -eq 'CompletedUnread') 'Pending command selects approval before unread completion'
    [void][SwitcherTestNative]::PostMessage([IntPtr]$aiFixtures[0].Handle,0x8108,[IntPtr]::new(3),[IntPtr]::Zero)
    Wait-Until { (Read-State).Windows[0].Activity -eq 'Idle' } 'approval clears when the fixture returns to idle'
    Invoke-Command 'pending'
    Assert-That ((Read-State).CurrentApp -eq 'codex' -and (Read-State).Windows[1].Activity -eq 'Idle' -and (Read-State).Windows[1].Caption -eq '') 'Visiting completion clears the badge and restores the one-line card'
    Invoke-Command 'pending'
    Assert-That ((Read-State).PendingCount -eq 0 -and (Read-State).LastMessage -like '*没有*') 'Empty pending queue reports a short status'
    Wait-Until { $aiS=Read-State; @($aiS.Windows | Where-Object Activity -eq 'Idle').Count -eq $aiIds.Count } 'idle after work completion'
    Start-Sleep -Milliseconds 2300
    Assert-That ((Read-State).AnimationTicks -eq $aiAfterIdle) 'Disabled stop controls and Stop recording do not cause false activity'

    [void][SwitcherTestNative]::PostMessage([IntPtr]$aiFixtures[2].Handle,0x8108,[IntPtr]::new(4),[IntPtr]::Zero)
    Wait-Until { $aiReading = (Read-State).Windows[2]; $aiReading.Activity -eq 'Unknown' -and $aiReading.ActivitySource -eq 'accessibility' } 'unknown activity without supported controls'
    Assert-That ((Read-State).Windows[2].ActivitySource -eq 'accessibility') 'Open windows without supported controls stay pending'
    [void][SwitcherTestNative]::PostMessage([IntPtr]$aiFixtures[2].Handle,0x8108,[IntPtr]::Zero,[IntPtr]::Zero)

    Invoke-Command 'antigravity'
    $aiState=Read-State
    Assert-That (Test-Frame $aiFixtures[0].Handle $aiState.AiArea) 'Switch positions the selected window in the lower region'
    Assert-That ($aiState.Windows[0].Handle -eq $aiFixtures[0].Handle -and $aiState.Windows[1].Handle -eq $aiFixtures[1].Handle) 'Distinguishes multiple windows of the same process'

    Focus-Fixture $aiFixtures[0].Handle
    Send-Keys ([byte[]]@(0x5B,0x25))
    Start-Sleep -Milliseconds 550
    Send-Keys ([byte[]]@(0x1B))
    $aiSnapped = [SwitcherTestNative]::Frame([IntPtr]$aiFixtures[0].Handle)
    Assert-That ($aiSnapped.Bottom -le $aiState.BarBounds.Y + 2 -and $aiSnapped.Right -le $aiState.WorkArea.X + [Math]::Ceiling($aiState.WorkArea.Width / 2) + 12) 'Windows native Win+Left snap avoids the toolbar'

    [void][SwitcherTestNative]::ShowWindowAsync([IntPtr]$aiFixtures[0].Handle,6)
    Wait-Until { [SwitcherTestNative]::IsIconic([IntPtr]$aiFixtures[0].Handle) } 'minimize fixture'
    Invoke-Command 'antigravity'
    Assert-That (-not [SwitcherTestNative]::IsIconic([IntPtr]$aiFixtures[0].Handle) -and (Test-Frame $aiFixtures[0].Handle (Read-State).AiArea)) 'Restores a minimized window without relaunching it'

    [void][SwitcherTestNative]::ShowWindowAsync([IntPtr]$aiFixtures[0].Handle,3)
    Wait-Until { [SwitcherTestNative]::IsZoomed([IntPtr]$aiFixtures[0].Handle) } 'maximize fixture'
    $aiMaximized = [SwitcherTestNative]::Frame([IntPtr]$aiFixtures[0].Handle)
    Assert-That ($aiMaximized.Bottom -le (Read-State).BarBounds.Y + 2) 'Windows maximize avoids the toolbar'
    Invoke-Command 'antigravity'
    Assert-That (-not [SwitcherTestNative]::IsZoomed([IntPtr]$aiFixtures[0].Handle) -and (Test-Frame $aiFixtures[0].Handle (Read-State).AiArea)) 'Restores a maximized window into the AI area'

    $aiCompleted = (Read-State).CompletedCommands
    Send-Keys ([byte[]]@(0x11,0x12,0x32))
    Wait-Until { $aiS=Read-State; $aiS.CompletedCommands -gt $aiCompleted -and -not $aiS.Busy -and $aiS.CurrentApp -eq 'codex' } 'actual Ctrl+Alt+2 keyboard shortcut'
    Assert-That (Test-Frame $aiFixtures[1].Handle (Read-State).AiArea) 'A real global hotkey switches directly to the second AI'
    Assert-That ([SwitcherTestNative]::GetForegroundWindow().ToInt64() -eq $aiFixtures[1].Handle) 'Global hotkey also activates the target AI window'
    Invoke-Hotkey ([byte[]]@(0x11,0x12,0x33)) 'third slot shortcut'
    Assert-That ((Read-State).CurrentApp -eq 'muse') 'Ctrl+Alt+3 switches to Muse'
    Invoke-Hotkey ([byte[]]@(0x11,0x12,0x34)) 'fourth slot shortcut'
    Assert-That ((Read-State).CurrentApp -eq 'claude') 'Ctrl+Alt+4 switches to Claude'
    Invoke-Hotkey ([byte[]]@(0x11,0x12,0x32)) 'switch back to ChatGPT'
    Invoke-Hotkey ([byte[]]@(0x11,0x12,0x35)) 'fifth slot shortcut'
    Assert-That ((Read-State).CurrentApp -eq 'deepseek' -and (Test-Frame $aiFixtures[4].Handle (Read-State).AiArea)) 'Ctrl+Alt+5 activates and positions the fifth AI'
    Invoke-Hotkey ([byte[]]@(0x11,0x12,0x37)) 'previous shortcut'
    Assert-That ((Read-State).CurrentApp -eq 'codex') 'Ctrl+Alt+7 switches back to the previous AI'
    Invoke-Hotkey ([byte[]]@(0x11,0x12,0x38)) 'expand shortcut'
    Assert-That ((Read-State).Expanded -and (Test-Frame $aiFixtures[1].Handle (Read-State).WorkArea)) 'Ctrl+Alt+8 expands within the remaining work area'
    Invoke-Hotkey ([byte[]]@(0x11,0x12,0x38)) 'restore shortcut'
    Assert-That (-not (Read-State).Expanded -and (Test-Frame $aiFixtures[1].Handle (Read-State).AiArea)) 'Ctrl+Alt+8 restores expansion to the lower region'
    Invoke-Hotkey ([byte[]]@(0x80)) 'F17 shortcut'
    Assert-That ((Read-State).CurrentApp -eq 'deepseek') 'Macro key F17 switches to the fifth AI'

    Invoke-Command 'splitTopBottom'
    $aiSplit = Read-State
    $aiArea = $aiSplit.WorkArea
    $aiCut = [int][Math]::Floor($aiArea.Height / 2)
    $aiUpper = @{ X=$aiArea.X; Y=$aiArea.Y; Width=$aiArea.Width; Height=$aiCut }
    $aiLower = @{ X=$aiArea.X; Y=$aiArea.Y+$aiCut; Width=$aiArea.Width; Height=$aiArea.Height-$aiCut }
    Assert-That ($aiSplit.Split -eq 'TopBottom' -and (Test-Frame $aiFixtures[4].Handle $aiUpper) -and
        (Test-Frame $aiFixtures[1].Handle $aiLower) -and
        [SwitcherTestNative]::Frame([IntPtr]$aiFixtures[1].Handle).Bottom -le $aiSplit.BarBounds.Y) 'Top/bottom splits the toolbar monitor above the AppBar'
    Invoke-Command 'splitLeftRight'
    $aiSplit = Read-State
    $aiLandscape = $aiDuring.Monitors | Where-Object { $_.Device -ne $aiSplit.Monitor -and $_.Bounds.Width -ge $_.Bounds.Height } |
        Sort-Object -Property @{Expression={$_.Bounds.X}}, @{Expression={$_.Primary}; Descending=$true} | Select-Object -First 1
    $aiArea = if ($aiLandscape) { $aiLandscape.WorkArea } else { $aiSplit.WorkArea }
    $aiCut = [int][Math]::Floor($aiArea.Width / 2)
    $aiLeft = @{ X=$aiArea.X; Y=$aiArea.Y; Width=$aiCut; Height=$aiArea.Height }
    $aiRight = @{ X=$aiArea.X+$aiCut; Y=$aiArea.Y; Width=$aiArea.Width-$aiCut; Height=$aiArea.Height }
    Assert-That ($aiSplit.Split -eq 'LeftRight' -and (Test-Frame $aiFixtures[4].Handle $aiLeft) -and
        (Test-Frame $aiFixtures[1].Handle $aiRight)) 'Left/right splits the selected landscape work area or falls back to the toolbar monitor'
    Invoke-Hotkey ([byte[]]@(0x11,0x12,0x48)) 'hide all shortcut'
    Wait-Until { @(Get-Content -LiteralPath $aiReady -Raw -Encoding UTF8 | ConvertFrom-Json | Where-Object { [SwitcherTestNative]::IsIconic([IntPtr]$_.Handle) }).Count -eq $aiIds.Count } 'all AI windows are minimized'
    Assert-That ((Read-State).Parked) 'Ctrl+Alt+H hides all five AI windows'
    Invoke-Command 'toggleAi'
    Assert-That (-not (Read-State).Parked -and (Test-Frame $aiFixtures[4].Handle $aiLeft) -and
        (Test-Frame $aiFixtures[1].Handle $aiRight) -and
        [SwitcherTestNative]::GetForegroundWindow().ToInt64() -eq $aiFixtures[4].Handle) 'Showing all AI restores split positions and prior AI focus'
    Assert-That ((Read-State).WheelHook) 'The no-activate toolbar installs the wheel hook'
    $aiBar = (Read-State).BarBounds
    [void][SwitcherTestNative]::SetCursorPos($aiBar.X + 45,$aiBar.Y + 24)
    [SwitcherTestNative]::mouse_event(0x0800,0,0,120,[UIntPtr]::Zero)
    [SwitcherTestNative]::mouse_event(0x0800,0,0,120,[UIntPtr]::Zero)
    Wait-Until { $aiS=Read-State; -not $aiS.Busy -and $aiS.CurrentApp -eq 'claude' } 'debounced toolbar wheel switches to the preceding slot'
    $aiSingle = Read-State
    Assert-That ($aiSingle.Split -eq 'None' -and (Test-Frame $aiFixtures[3].Handle $aiSingle.AiArea) -and
        (Test-Frame $aiFixtures[4].Handle $aiSingle.AiArea) -and (Test-Frame $aiFixtures[1].Handle $aiSingle.AiArea)) 'Switching slots returns the split pair to the toolbar monitor AI area'

    Focus-Fixture $aiWork.Handle
    Wait-Until { [SwitcherTestNative]::GetForegroundWindow().ToInt64() -eq $aiWork.Handle -and (Read-State).ReturnHandle -eq $aiWork.Handle } 'record work window'
    $aiCompleted = (Read-State).CompletedCommands
    Send-Keys ([byte[]]@(0x11,0x12,0x32))
    Wait-Until { $aiS=Read-State; $aiS.CompletedCommands -gt $aiCompleted -and -not $aiS.Busy -and [SwitcherTestNative]::GetForegroundWindow().ToInt64() -eq $aiFixtures[1].Handle } 'hotkey switches away from work'
    Invoke-Hotkey ([byte[]]@(0x11,0x12,0x36)) 'return-work shortcut'
    Wait-Until { [SwitcherTestNative]::GetForegroundWindow().ToInt64() -eq $aiWork.Handle } 'return-work focus'
    Assert-That ($true) 'Returns keyboard focus to the work window'
    Invoke-Command 'splitLeftRight'
    Invoke-Hotkey ([byte[]]@(0x11,0x12,0x39)) 'reset shortcut'
    $aiReset = Read-State
    Assert-That ($aiReset.Split -eq 'None' -and
        @($aiFixtures | Where-Object { -not (Test-Frame $_.Handle $aiReset.AiArea) }).Count -eq 0) 'Ctrl+Alt+9 returns all five AI windows to the toolbar monitor AI area'
    Invoke-Command 'expand'
    Invoke-Hotkey ([byte[]]@(0x84)) 'F21 shortcut'
    Assert-That (-not (Read-State).Expanded -and (Test-Frame $aiFixtures[1].Handle (Read-State).AiArea)) 'Macro key F21 resets the expanded window'
    Add-Type -AssemblyName System.Drawing
    $aiBar = (Read-State).BarBounds
    $aiImage = [System.Drawing.Bitmap]::new([int]$aiBar.Width,[int]$aiBar.Height)
    $aiGraphics = [System.Drawing.Graphics]::FromImage($aiImage)
    try { $aiGraphics.CopyFromScreen([int]$aiBar.X,[int]$aiBar.Y,0,0,$aiImage.Size); $aiImage.Save((Join-Path $aiOutput 'toolbar.png')) }
    finally { $aiGraphics.Dispose(); $aiImage.Dispose() }

    $aiDuplicate = Start-Process -FilePath $aiExe -ArgumentList @('--data-dir', ('"' + $aiData + '"')) -WindowStyle Hidden -PassThru
    Assert-That ($aiDuplicate.WaitForExit(5000) -and $aiDuplicate.ExitCode -eq 0 -and -not $aiAppProcess.HasExited) 'A duplicate launch reuses the existing instance'
    Invoke-Command 'hide'
    Wait-Until { (Read-State).Hidden } 'hide toolbar'
    $aiHiddenDiagnosis = Diagnose (Join-Path $aiOutput 'hidden.json')
    $aiHiddenMonitor = $aiHiddenDiagnosis.Monitors | Where-Object Device -eq $aiState.Monitor
    Assert-That ($aiHiddenMonitor.WorkArea.Height -eq $aiBeforeMonitor.WorkArea.Height) 'Hiding the toolbar releases its reservation'
    Invoke-Command 'show'
    Wait-Until { (Read-State).ReservationVerified } 'restore reservation'
    Assert-That ($true) 'Showing the toolbar restores its reservation'
    Invoke-Command 'restore'
    Assert-That (@($aiFixtures | Where-Object { $aiRect=[SwitcherTestNative]::Frame([IntPtr]$_.Handle); [Math]::Abs($aiRect.Top-$_.Bounds.Y) -gt 10 }).Count -eq 0) 'Can undo the window positions changed this session'
    Invoke-Command 'exit'
    Assert-That ($aiAppProcess.WaitForExit(5000)) 'Exits cleanly'
    $aiAfter = Diagnose (Join-Path $aiOutput 'after.json')
    $aiAfterMonitor = $aiAfter.Monitors | Where-Object Device -eq $aiState.Monitor
    Assert-That ($aiAfterMonitor.WorkArea.Height -eq $aiBeforeMonitor.WorkArea.Height) 'Exiting restores the original desktop work area'
    $aiResult = [ordered]@{ Passed=$aiChecks.Count; Checks=$aiChecks; Output=$aiOutput }
    Write-Json (Join-Path $aiOutput 'results.json') $aiResult
    Write-Output "ALL PASSED: $($aiChecks.Count) checks. $aiOutput"
}
finally {
    if ($aiAppProcess -and -not $aiAppProcess.HasExited) {
        try { Invoke-Command 'exit'; [void]$aiAppProcess.WaitForExit(3000) } catch { }
        if (-not $aiAppProcess.HasExited) { Stop-Process -Id $aiAppProcess.Id -Force }
    }
    if ($aiFixtureProcess -and -not $aiFixtureProcess.HasExited) { Stop-Process -Id $aiFixtureProcess.Id -Force }
    if ($aiWorkProcess -and -not $aiWorkProcess.HasExited) { Stop-Process -Id $aiWorkProcess.Id -Force }
    [void][SwitcherTestNative]::SetForegroundWindow($aiOriginalForeground)
    [void][SwitcherTestNative]::SetCursorPos($aiOriginalCursor.X,$aiOriginalCursor.Y)
}
