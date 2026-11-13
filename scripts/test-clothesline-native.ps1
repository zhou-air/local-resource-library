[CmdletBinding()]
param(
    [string]$MainExecutable,
    [string]$ShelfExecutable,
    [string]$EvidenceDirectory,
    [switch]$CompanionOnly,
    [switch]$CaptureWindow,
    [switch]$PreflightOnly
)

# Run on an unlocked interactive desktop, with no simultaneous mouse automation.
# This script creates an isolated library and two uniquely named Explorer windows.
# It sends real input only after checking the owning window/process at each endpoint.
# It never uses the user's library or clipboard and never kills Explorer processes.
$ErrorActionPreference = 'Stop'
$workspace = Split-Path $PSScriptRoot -Parent
if (-not $MainExecutable) { $MainExecutable = Join-Path $workspace 'src\LocalResourceLibrary.WinUI\bin\Release\net10.0-windows10.0.19041.0\win-x64\LocalResourceLibrary.WinUI.exe' }
if (-not $ShelfExecutable) { $ShelfExecutable = Join-Path (Split-Path $MainExecutable -Parent) 'clothesline\LocalResourceLibrary.Clothesline.exe' }
if (-not (Test-Path -LiteralPath $ShelfExecutable)) { throw "Build the companion first: $ShelfExecutable" }
if (-not $CompanionOnly -and -not (Test-Path -LiteralPath $MainExecutable)) { throw "Build the WinUI application first: $MainExecutable" }
if (-not (Get-Command python -ErrorAction SilentlyContinue)) { throw 'Python is required for independent SQLite readback.' }
if ($PreflightOnly) {
    [ordered]@{ preflight='passed'; main=$MainExecutable; companion=$ShelfExecutable; desktop_input='not performed' } | ConvertTo-Json
    exit 0
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
if (-not ('ClotheslineNativeInput' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ClotheslineNativeInput {
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X,Y; public POINT(int x,int y){X=x;Y=y;} }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx,dy; public uint mouseData,dwFlags,time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort key,scan; public uint flags,time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mouse; [FieldOffset(0)] public KEYBDINPUT keyboard; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public INPUTUNION input; }
    [DllImport("user32.dll",SetLastError=true)] static extern uint SendInput(uint count,INPUT[] inputs,int size);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd,int command);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd,out RECT r);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd,IntPtr hdc,uint flags);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    public static void Mouse(uint flags) { var i=new INPUT{type=0,input=new INPUTUNION{mouse=new MOUSEINPUT{dwFlags=flags}}}; if(SendInput(1,new[]{i},Marshal.SizeOf(typeof(INPUT)))!=1)throw new InvalidOperationException("Mouse input rejected"); }
    public static void Key(ushort key,bool up) { var i=new INPUT{type=1,input=new INPUTUNION{keyboard=new KEYBDINPUT{key=key,flags=up?2u:0u}}}; if(SendInput(1,new[]{i},Marshal.SizeOf(typeof(INPUT)))!=1)throw new InvalidOperationException("Keyboard input rejected"); }
}
'@
}

$runId = [Guid]::NewGuid().ToString('N')
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('LocalResourceLibrary-ClotheslineNative-' + $runId)
$dataDir = Join-Path $fixture 'library'
$sourceDir = Join-Path $fixture 'source'
$targetDir = Join-Path $fixture 'destination'
if (-not $EvidenceDirectory) { $EvidenceDirectory = Join-Path $workspace ('artifacts\clothesline-native-' + $runId) }
New-Item -ItemType Directory -Path $dataDir,$sourceDir,$targetDir,$EvidenceDirectory -Force | Out-Null
$record = [ordered]@{
    result='running'; fixture=$fixture; data_dir=$dataDir; evidence_dir=$EvidenceDirectory;
    main_exe=$MainExecutable; shelf_exe=$ShelfExecutable; companion_only=[bool]$CompanionOnly;
    checks=@(); original_database='Never opened'; clipboard='Never accessed'; screenshots='None';
    limitations=@('One current display/DPI configuration only; no visual smoothness claim.')
}
$shelfProjectId = '26b4d4ba0f1245d7bf79321f7e014e11'
$mainProcess = $null
$shelfProcess = $null
$mainRoot = $null
$shelfRoot = $null
$sourceWindow = $null
$targetWindow = $null
$openedFolderWindow = $null
$shell = $null
$dragInProgress = $false
$temporarilyHiddenShelves = @()
$initialForeground = [ClotheslineNativeInput]::GetForegroundWindow()
$initialCursor = [ClotheslineNativeInput+POINT]::new(0,0)
[ClotheslineNativeInput]::GetCursorPos([ref]$initialCursor) | Out-Null
[ClotheslineNativeInput]::SetThreadDpiAwarenessContext([IntPtr]::new(-4)) | Out-Null
$screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$record.display = @{ x=$screen.X; y=$screen.Y; width=$screen.Width; height=$screen.Height }

function Check([string]$name,[bool]$passed) {
    if (-not $passed) { throw "Check failed: $name" }
    $script:record.checks += $name
    Write-Host "PASS: $name"
}
function Wait-For([scriptblock]$condition,[string]$description,[int]$seconds=12) {
    $until = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $answer = & $condition
        if ($answer) { return $answer }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $until)
    throw "Timed out: $description"
}
function Find-ProcessWindow([int]$processId,[string]$automationId='') {
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$processId)
    $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$condition)
    foreach ($window in $windows) {
        if (-not $automationId -or $window.Current.AutomationId -eq $automationId) { return $window }
    }
    return $null
}
function Find-Control($root,[string]$id) {
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
}
function Find-OwnedPopup([int]$processId,[string]$id) {
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$processId),
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id))
    return [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
}
function Invoke-Control($element) {
    if (-not $element) { throw 'Cannot invoke a missing control.' }
    $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 200
}
function Native-Point([double]$x,[double]$y,[IntPtr]$requiredWindow,[int]$requiredProcess=0) {
    $point = [ClotheslineNativeInput+POINT]::new([int]$x,[int]$y)
    $actual = [ClotheslineNativeInput]::GetAncestor([ClotheslineNativeInput]::WindowFromPoint($point),2)
    $actualPid = [uint32]0
    [ClotheslineNativeInput]::GetWindowThreadProcessId($actual,[ref]$actualPid) | Out-Null
    if (($requiredWindow -ne [IntPtr]::Zero -and $actual -ne $requiredWindow) -or ($requiredProcess -gt 0 -and $actualPid -ne $requiredProcess)) {
        throw "Input endpoint occluded: ($x,$y), actual HWND=$actual PID=$actualPid; expected HWND=$requiredWindow PID=$requiredProcess. No drop/click will be injected."
    }
}
function Click-Native($element,[int]$processId,[bool]$right=$false,[bool]$ctrl=$false) {
    $box = $element.Current.BoundingRectangle
    $x = $box.Left + $box.Width/2; $y = $box.Top + $box.Height/2
    [ClotheslineNativeInput]::SetCursorPos([int]$x,[int]$y) | Out-Null
    Native-Point $x $y ([IntPtr]::Zero) $processId
    if ($ctrl) { [ClotheslineNativeInput]::Key(17,$false) }
    try {
        [ClotheslineNativeInput]::Mouse($(if ($right) {8} else {2}))
        Start-Sleep -Milliseconds 65
        [ClotheslineNativeInput]::Mouse($(if ($right) {16} else {4}))
    }
    finally { if ($ctrl) { [ClotheslineNativeInput]::Key(17,$true) } }
    Start-Sleep -Milliseconds 220
}
function Cancel-Drag {
    if ($script:dragInProgress) {
        [ClotheslineNativeInput]::Key(27,$false); [ClotheslineNativeInput]::Key(27,$true)
        [ClotheslineNativeInput]::Mouse(4)
        $script:dragInProgress = $false
    }
}
function Move-Drag([double]$fromX,[double]$fromY,[double]$toX,[double]$toY,[int]$steps=18) {
    for ($i=1; $i -le $steps; $i++) {
        [ClotheslineNativeInput]::SetCursorPos([int]($fromX+($toX-$fromX)*$i/$steps),[int]($fromY+($toY-$fromY)*$i/$steps)) | Out-Null
        if ($i -lt $steps) { Start-Sleep -Milliseconds 35 }
    }
}
function Start-Drag([double]$x,[double]$y,[IntPtr]$hwnd,[int]$processId=0) {
    [ClotheslineNativeInput]::SetCursorPos([int]$x,[int]$y) | Out-Null
    Native-Point $x $y $hwnd $processId
    [ClotheslineNativeInput]::Mouse(2)
    $script:dragInProgress = $true
    Start-Sleep -Milliseconds 110
}
function Finish-Drag([double]$x,[double]$y,[IntPtr]$hwnd,[int]$processId=0) {
    Native-Point $x $y $hwnd $processId
    Start-Sleep -Milliseconds 250
    $cursorBeforeDrop = [ClotheslineNativeInput+POINT]::new(0,0)
    [ClotheslineNativeInput]::GetCursorPos([ref]$cursorBeforeDrop) | Out-Null
    if ([Math]::Abs($cursorBeforeDrop.X-$x) -gt 2 -or [Math]::Abs($cursorBeforeDrop.Y-$y) -gt 2) {
        throw 'Pointer moved away from the verified drop endpoint; no drop will be injected.'
    }
    Native-Point $x $y $hwnd $processId
    [ClotheslineNativeInput]::Mouse(4)
    $script:dragInProgress = $false
    Start-Sleep -Milliseconds 450
}
function Shelf-Command([string[]]$commands) {
    $args = @('--data-dir',('"'+$dataDir+'"')) + $commands
    $p = Start-Process -FilePath $ShelfExecutable -ArgumentList $args -WindowStyle Hidden -PassThru
    if (-not $p.WaitForExit(10000)) { throw 'Companion IPC command did not return.' }
    if ($p.ExitCode -ne 0) { throw "Companion IPC command exited with $($p.ExitCode)." }
}
function Shelf-IsVisible {
    if (-not $script:shelfRoot) { return $false }
    $r = (New-Object ClotheslineNativeInput+RECT)
    [ClotheslineNativeInput]::GetWindowRect([IntPtr]$script:shelfRoot.Current.NativeWindowHandle,[ref]$r) | Out-Null
    return $r.Top -ge $screen.Top -and ($r.Bottom-$r.Top) -gt 60 -and $r.Bottom -gt $screen.Top + 60
}
function Show-Shelf {
    Shelf-Command @('--show')
    Wait-For { Shelf-IsVisible } 'shelf revealed' | Out-Null
    # Keep the fixture open while cross-process UIA resolves cards, even on a busy desktop.
    [ClotheslineNativeInput]::SetCursorPos([int]($screen.Left+$screen.Width/2),[int]($screen.Top+20*$record.display.dpi/96)) | Out-Null
    Start-Sleep -Milliseconds 450
}
function Save-ShelfSnapshot {
    if (-not $CaptureWindow) { return }
    $rect = (New-Object ClotheslineNativeInput+RECT)
    $hwnd = [IntPtr]$script:shelfRoot.Current.NativeWindowHandle
    [ClotheslineNativeInput]::GetWindowRect($hwnd,[ref]$rect) | Out-Null
    $bitmap = [Drawing.Bitmap]::new(($rect.Right-$rect.Left),($rect.Bottom-$rect.Top))
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $dc = $graphics.GetHdc()
    try { $ok = [ClotheslineNativeInput]::PrintWindow($hwnd,$dc,2) }
    finally { $graphics.ReleaseHdc($dc); $graphics.Dispose() }
    try {
        if ($ok) {
            $path=Join-Path $EvidenceDirectory 'shelf-window.png'
            $bitmap.Save($path,[Drawing.Imaging.ImageFormat]::Png)
            $script:record.screenshots=@{ path=$path; method='PrintWindow on isolated fixture shelf HWND only; no desktop capture'; visual_review='not yet inspected' }
        } else { $script:record.screenshots='PrintWindow returned false; no screenshot claimed' }
    } finally { $bitmap.Dispose() }
}
function Read-Database([string]$mode='read') {
    $json = & python (Join-Path $EvidenceDirectory 'fixture.py') $dataDir $mode
    if ($LASTEXITCODE -ne 0) { throw 'Isolated SQLite fixture/readback failed.' }
    if ($json) { return ($json | ConvertFrom-Json) }
}
function Wait-ShelfCount([int]$count) {
    Wait-For { $s=Read-Database; if ($s.shelf.Count -eq $count) { $s } } "shelf contains $count references" 18
}
function Open-FixtureExplorer([string]$folder,[int]$x,[int]$y,[int]$width,[int]$height) {
    $script:shell.Open($folder)
    $window = Wait-For {
        foreach ($w in @($script:shell.Windows())) {
            try {
                if ($w.LocationURL -and ([Uri]$w.LocationURL).IsFile -and
                    [string]::Equals(([Uri]$w.LocationURL).LocalPath.TrimEnd('\'),$folder.TrimEnd('\'),[StringComparison]::OrdinalIgnoreCase)) { return $w }
            } catch { }
        }
        return $null
    } "Explorer window for $folder" 20
    $hwnd = [IntPtr]::new([long]$window.HWND)
    [ClotheslineNativeInput]::ShowWindow($hwnd,9) | Out-Null
    [ClotheslineNativeInput]::SetWindowPos($hwnd,[IntPtr]::Zero,$x,$y,$width,$height,0x14) | Out-Null
    return $window
}
function Select-ExplorerSource {
    $view = $script:sourceWindow.Document
    $first = $true
    foreach ($item in @($view.Folder.Items())) {
        $flags = if ($first) { 1+4+8+16 } else { 1 }
        $view.SelectItem($item,$flags)
        $first = $false
    }
    $hwnd = [IntPtr]::new([long]$script:sourceWindow.HWND)
    [ClotheslineNativeInput]::SetForegroundWindow($hwnd) | Out-Null
    Start-Sleep -Milliseconds 350
    Check 'Explorer selected the three source entries' ($view.SelectedItems().Count -eq 3)
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::ListItem)
    $entries = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,$condition)
    foreach ($entry in $entries) { if ($entry.Current.Name -like 'A-*' -and -not $entry.Current.IsOffscreen) { return $entry } }
    throw 'Explorer did not expose the uniquely named fixture file through UI Automation.'
}
function Drag-ExplorerToShelf([switch]$QuickRelease) {
    Shelf-Command @('--hide')
    Start-Sleep -Milliseconds 400
    $entry = Select-ExplorerSource
    $box = $entry.Current.BoundingRectangle
    $x=$box.Left+[Math]::Min(35,$box.Width/2); $y=$box.Top+$box.Height/2
    $edgeX=$screen.Left+$screen.Width/2; $edgeY=$screen.Top+1
    Start-Drag $x $y ([IntPtr]::new([long]$script:sourceWindow.HWND))
    try {
        Move-Drag $x $y $edgeX $edgeY
        $wakeWatch = [Diagnostics.Stopwatch]::StartNew()
        if ($QuickRelease) {
            # Do not spend the opening interval on cross-process UIA queries before releasing.
            Start-Sleep -Milliseconds 45
            Native-Point $edgeX $edgeY ([IntPtr]::Zero) $script:shelfProcess.Id
            [ClotheslineNativeInput]::Mouse(4)
            $script:dragInProgress = $false
            $script:record.quick_release_ms = $wakeWatch.ElapsedMilliseconds
            Start-Sleep -Milliseconds 450
            return
        }
        Wait-For { Shelf-IsVisible } 'actual Explorer OLE drag reveals top edge' 6 | Out-Null
        Check 'Valid OLE drag bypasses the 750ms hover dwell' ($wakeWatch.ElapsedMilliseconds -lt 650)
        Start-Sleep -Milliseconds 450
        $dropY=$screen.Top+90
        Move-Drag $edgeX $edgeY $edgeX $dropY 8
        Finish-Drag $edgeX $dropY ([IntPtr]::Zero) $script:shelfProcess.Id
    }
    finally { Cancel-Drag }
}
function Find-Card([string]$itemId) {
    return Wait-For { Find-Control $script:shelfRoot ('Card_'+$itemId) } "card $itemId"
}

$fixturePython = @'
import json,pathlib,sqlite3,sys
data=pathlib.Path(sys.argv[1]); mode=sys.argv[2]
con=sqlite3.connect(data/'library.db',timeout=15); con.row_factory=sqlite3.Row
shelf='26b4d4ba0f1245d7bf79321f7e014e11'
if mode=='associate':
    con.execute("INSERT OR IGNORE INTO Project(id,name,name_key,description,sort_order) VALUES('native-other','Native retained project','NATIVE RETAINED PROJECT','',1)")
    con.execute("INSERT OR IGNORE INTO ProjectItem(project_id,item_id) SELECT 'native-other',item_id FROM ProjectItem WHERE project_id=?",(shelf,)); con.commit()
elif mode=='seed-existing':
    p=data.parent/'existing-library-reference.txt'; p.write_text('Existing fixture resource',encoding='utf-8')
    now='2026-10-21T00:00:00.0000000+00:00'
    con.execute("INSERT OR IGNORE INTO Item(id,type,target,path_key,alias,created_at,updated_at) VALUES('native-existing','file',?,?,?, ?,?)",(str(p),str(p).upper(),'Existing fixture reference',now,now)); con.commit()
else:
    rows=[dict(r) for r in con.execute('SELECT Item.id,Item.type,Item.target,Item.alias FROM Item JOIN ProjectItem ON Item.id=ProjectItem.item_id WHERE ProjectItem.project_id=? ORDER BY Item.target',(shelf,))]
    items=[dict(r) for r in con.execute('SELECT id,type,target FROM Item')]
    other=[r[0] for r in con.execute("SELECT item_id FROM ProjectItem WHERE project_id='native-other'")]
    print(json.dumps(dict(shelf=rows,items=items,other=other,integrity=con.execute('PRAGMA integrity_check').fetchone()[0],foreign_keys=len(con.execute('PRAGMA foreign_key_check').fetchall())),ensure_ascii=True))
con.close()
'@
$fixturePython | Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'fixture.py') -Encoding utf8

try {
    # Avoid competing with an existing user library's normal Ctrl+Alt+L registration.
    [IO.File]::WriteAllText((Join-Path $dataDir 'clothesline-settings.json'),'{"Hotkey":"Ctrl+Alt+Shift+F24"}',[Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText((Join-Path $sourceDir 'A-测试.txt'),'Clothesline native fixture original',[Text.UTF8Encoding]::new($false))
    $bitmap = [Drawing.Bitmap]::new(80,50)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try { $graphics.Clear([Drawing.Color]::SteelBlue); $bitmap.Save((Join-Path $sourceDir 'B-image.png'),[Drawing.Imaging.ImageFormat]::Png) }
    finally { $graphics.Dispose(); $bitmap.Dispose() }
    New-Item -ItemType Directory -Path (Join-Path $sourceDir 'C-folder') | Out-Null
    [IO.File]::WriteAllText((Join-Path $sourceDir 'C-folder\child.txt'),'Folder child stays at its source',[Text.UTF8Encoding]::new($false))

    if ($CompanionOnly) {
        $shelfProcess = Start-Process -FilePath $ShelfExecutable -ArgumentList @('--data-dir',('"'+$dataDir+'"')) -WindowStyle Hidden -PassThru
    }
    else {
        $mainProcess = Start-Process -FilePath $MainExecutable -ArgumentList @('--data-dir',('"'+$dataDir+'"')) -WindowStyle Hidden -PassThru
        $mainRoot = Wait-For { Find-ProcessWindow $mainProcess.Id } 'isolated resource-library window' 30
        $shelfProcess = Wait-For {
            $candidate = Get-CimInstance Win32_Process -Filter "Name='LocalResourceLibrary.Clothesline.exe'" | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($dataDir) } | Select-Object -First 1
            if ($candidate) { Get-Process -Id $candidate.ProcessId }
        } 'resource library automatically starts isolated companion' 30
        Check 'Resource library automatically started the companion for the same data directory' ($null -ne $shelfProcess)
        [ClotheslineNativeInput]::ShowWindow([IntPtr]$mainRoot.Current.NativeWindowHandle,6) | Out-Null
    }
    $record.main_pid = if ($mainProcess) {$mainProcess.Id} else {$null}
    $record.shelf_pid = $shelfProcess.Id
    $shelfRoot = Wait-For { Find-ProcessWindow $shelfProcess.Id 'ClotheslineWindow' } 'shelf automation window' 20
    $record.display.dpi = [ClotheslineNativeInput]::GetDpiForWindow([IntPtr]$shelfRoot.Current.NativeWindowHandle)
    Wait-For { Test-Path -LiteralPath (Join-Path $dataDir 'library.db') } 'isolated database initialized' | Out-Null
    $shell = New-Object -ComObject Shell.Application
    $explorerWidth = [int][Math]::Max(450,($screen.Width-90)/2)
    $explorerHeight = [int][Math]::Max(400,$screen.Height-330)
    $sourceWindow = Open-FixtureExplorer $sourceDir ($screen.Left+20) ($screen.Top+280) $explorerWidth $explorerHeight
    $targetWindow = Open-FixtureExplorer $targetDir ($screen.Left+$explorerWidth+45) ($screen.Top+280) $explorerWidth $explorerHeight
    $record.explorer_hwnds = @([long]$sourceWindow.HWND,[long]$targetWindow.HWND)

    # Read UI Automation state and native geometry; no screenshot/appearance inspection.
    $fullScreenFixture = New-Object System.Windows.Forms.Form
    try {
        $fullScreenFixture.FormBorderStyle = [System.Windows.Forms.FormBorderStyle]::None
        $fullScreenFixture.StartPosition = [System.Windows.Forms.FormStartPosition]::Manual
        $fullScreenFixture.Bounds = $screen
        $fullScreenFixture.ShowInTaskbar = $false
        $fullScreenFixture.TopMost = $true
        $fullScreenFixture.Show(); $fullScreenFixture.Activate()
        [System.Windows.Forms.Application]::DoEvents()
        [ClotheslineNativeInput]::SetWindowPos($fullScreenFixture.Handle,[IntPtr]::new(-1),$screen.Left,$screen.Top,$screen.Width,$screen.Height,0x40) | Out-Null
        [System.Windows.Forms.Application]::DoEvents()
        [ClotheslineNativeInput]::SetForegroundWindow($fullScreenFixture.Handle) | Out-Null
        [ClotheslineNativeInput]::SetCursorPos([int]($screen.Left+$screen.Width/2),[int]($screen.Top+$screen.Height/2)) | Out-Null
        Native-Point ($screen.Left+$screen.Width/2) ($screen.Top+$screen.Height/2) $fullScreenFixture.Handle
        [ClotheslineNativeInput]::Mouse(2); [ClotheslineNativeInput]::Mouse(4)
        [System.Windows.Forms.Application]::DoEvents()
        [ClotheslineNativeInput]::SetCursorPos([int]($screen.Left+$screen.Width/2),$screen.Top+1) | Out-Null
        Start-Sleep -Milliseconds 1100
        Check 'Fullscreen foreground suppresses automatic peek and reveal' (-not [ClotheslineNativeInput]::IsWindowVisible([IntPtr]$shelfRoot.Current.NativeWindowHandle))
    } finally { $fullScreenFixture.Close(); $fullScreenFixture.Dispose() }
    [ClotheslineNativeInput]::SetCursorPos([int]($screen.Left+$screen.Width/2),$screen.Top+400) | Out-Null
    [ClotheslineNativeInput]::SetForegroundWindow([IntPtr]::new([long]$targetWindow.HWND)) | Out-Null
    Wait-For { [ClotheslineNativeInput]::IsWindowVisible([IntPtr]$shelfRoot.Current.NativeWindowHandle) } 'top strip restores after fullscreen' 4 | Out-Null
    # Existing shelves share the same top edge. Hide only their native surface during input
    # tests, without sending commands, stopping processes, or opening their databases.
    foreach ($other in @(Get-Process -Name LocalResourceLibrary.Clothesline -ErrorAction SilentlyContinue)) {
        if ($other.Id -eq $shelfProcess.Id) { continue }
        $otherRoot = Find-ProcessWindow $other.Id 'ClotheslineWindow'
        if ($otherRoot) {
            $otherHandle = [IntPtr]$otherRoot.Current.NativeWindowHandle
            if ([ClotheslineNativeInput]::IsWindowVisible($otherHandle)) {
                $temporarilyHiddenShelves += $otherHandle
                [ClotheslineNativeInput]::ShowWindow($otherHandle,0) | Out-Null
            }
        }
    }
    foreach ($fraction in @(.1,.9)) {
        [ClotheslineNativeInput]::SetCursorPos([int]($screen.Left+$screen.Width*$fraction),$screen.Top+1) | Out-Null
        Start-Sleep -Milliseconds 900
        Check "Outer top region $fraction does not wake shelf" ($shelfRoot.Current.ItemStatus -eq 'Hidden')
    }
    $centerX=[int]($screen.Left+$screen.Width/2)
    [ClotheslineNativeInput]::SetCursorPos($centerX,$screen.Top+1) | Out-Null
    Wait-For { $shelfRoot.Current.ItemStatus -eq 'Peek' } 'immediate rope-only peek' 3 | Out-Null
    Start-Sleep -Milliseconds 200
    Check 'Early hover is Peek rather than full controls' ($shelfRoot.Current.ItemStatus -eq 'Peek')
    $peekRect=New-Object ClotheslineNativeInput+RECT
    [ClotheslineNativeInput]::GetWindowRect([IntPtr]$shelfRoot.Current.NativeWindowHandle,[ref]$peekRect) | Out-Null
    $dipScale=$record.display.dpi/96.0
    Check 'Peek geometry scales to 32 DIP' ([Math]::Abs(($peekRect.Bottom-$peekRect.Top)/$dipScale-32) -lt 1.5)
    [ClotheslineNativeInput]::SetCursorPos($centerX,[int]($screen.Top+20*$dipScale)) | Out-Null
    Wait-For { $shelfRoot.Current.ItemStatus -eq 'Open' } 'pointer down inside peek continues dwell' 3 | Out-Null
    Check 'Moving down within peek completes full reveal' $true
    [ClotheslineNativeInput]::SetCursorPos($centerX,$screen.Top+400) | Out-Null
    Shelf-Command @('--hide')
    Wait-For { $shelfRoot.Current.ItemStatus -eq 'Hidden' } 'reset before quick hover' 3 | Out-Null
    [ClotheslineNativeInput]::SetCursorPos($centerX,$screen.Top+1) | Out-Null
    Start-Sleep -Milliseconds 200
    [ClotheslineNativeInput]::SetCursorPos($centerX,$screen.Top+400) | Out-Null
    Wait-For {
        $phase = $shelfRoot.Current.ItemStatus
        if ($phase -in @('Open','Opening')) { throw 'Brief peek incorrectly expanded after leaving.' }
        $phase -eq 'Hidden'
    } 'brief peek withdraws without opening' 2 | Out-Null
    Check 'Leaving a brief peek cancels full reveal' $true

    Drag-ExplorerToShelf -QuickRelease
    $state = Wait-ShelfCount 3
    Check 'Real Explorer multi-file/folder drag reaches the top edge and creates three mounted references' ($state.shelf.Count -eq 3)
    Check 'Mounted targets are the original source paths' (@($state.shelf | Where-Object { -not $_.target.StartsWith($sourceDir,[StringComparison]::OrdinalIgnoreCase) }).Count -eq 0)
    Show-Shelf
    Save-ShelfSnapshot
    Drag-ExplorerToShelf
    $state = Wait-ShelfCount 3
    Check 'Repeating the real Explorer drag does not duplicate resources or shelf memberships' ($state.items.Count -eq 3)

    # Main-window integration is tested independently from the desktop drop code.
    if (-not $CompanionOnly) {
        Read-Database 'seed-existing' | Out-Null
        Shelf-Command @('--hide')
        [ClotheslineNativeInput]::ShowWindow([IntPtr]$mainRoot.Current.NativeWindowHandle,9) | Out-Null
        [ClotheslineNativeInput]::SetForegroundWindow([IntPtr]$mainRoot.Current.NativeWindowHandle) | Out-Null
        Invoke-Control (Find-Control $mainRoot 'RefreshButton')
        $all = Find-Control $mainRoot '@all'
        $all.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $existing = Wait-For { Find-Control $mainRoot 'native-existing' } 'existing resource row'
        Click-Native $existing $mainProcess.Id $true
        $mountMenu = Wait-For { Find-OwnedPopup $mainProcess.Id 'ResourceMountClotheslineMenu' } 'resource menu mount action'
        Invoke-Control $mountMenu
        $state = Wait-ShelfCount 4
        Check 'Resource-library context menu mounts an existing resource without recreating its ID' (@($state.shelf | Where-Object id -eq 'native-existing').Count -eq 1)
        Shelf-Command @('--hide')
        $navigation = Find-Control $mainRoot $shelfProjectId
        $navigation.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Wait-For { Find-Control $mainRoot 'native-existing' } 'fixed shelf group displays mounted existing resource' | Out-Null
        Check 'Fixed shelf group displays the synchronized mounted resource in the main application' $true
        [ClotheslineNativeInput]::ShowWindow([IntPtr]$mainRoot.Current.NativeWindowHandle,6) | Out-Null
    }

    # Select all three original cards with actual Ctrl-clicks, then drag to a real empty Explorer view.
    $state = Read-Database
    $originalItems = @($state.shelf | Where-Object { $_.target.StartsWith($sourceDir,[StringComparison]::OrdinalIgnoreCase) })
    [ClotheslineNativeInput]::SetForegroundWindow([IntPtr]::new([long]$targetWindow.HWND)) | Out-Null
    Show-Shelf
    for ($i=0; $i -lt $originalItems.Count; $i++) { Click-Native (Find-Card $originalItems[$i].id) $shelfProcess.Id $false ($i -gt 0) }
    $card = Find-Card $originalItems[0].id
    $box = $card.Current.BoundingRectangle
    $x=$box.Left+$box.Width/2; $y=$box.Top+$box.Height/2
    $targetRoot=[System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]::new([long]$targetWindow.HWND))
    $viewCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ClassNameProperty,'UIItemsView')
    $targetView=Wait-For { $targetRoot.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$viewCondition) } 'destination Explorer file view'
    $viewBox=$targetView.Current.BoundingRectangle
    # Aim at the actual file list, excluding Explorer's optional wide details/preview pane.
    $targetX=$viewBox.Left+$viewBox.Width*.65; $targetY=$viewBox.Top+$viewBox.Height*.55
    $beforeCancelledDrag=(Read-Database).shelf.Count
    Start-Drag $x $y ([IntPtr]::Zero) $shelfProcess.Id
    try { Move-Drag $x $y $targetX $targetY; Cancel-Drag } finally { Cancel-Drag }
    Start-Sleep -Milliseconds 350
    Check 'Cancelling native drag retains all shelf memberships and usable cards' (((Read-Database).shelf.Count -eq $beforeCancelledDrag) -and (Find-Card $originalItems[0].id).Current.IsEnabled)
    Show-Shelf
    $box=(Find-Card $originalItems[0].id).Current.BoundingRectangle
    $x=$box.Left+$box.Width/2; $y=$box.Top+$box.Height/2
    Start-Drag $x $y ([IntPtr]::Zero) $shelfProcess.Id
    try {
        Move-Drag $x $y $targetX $targetY
        Finish-Drag $targetX $targetY ([IntPtr]::new([long]$targetWindow.HWND))
    } finally { Cancel-Drag }
    Wait-For { (Test-Path -LiteralPath (Join-Path $targetDir 'A-测试.txt')) -and (Test-Path -LiteralPath (Join-Path $targetDir 'B-image.png')) -and (Test-Path -LiteralPath (Join-Path $targetDir 'C-folder\child.txt')) } 'real Explorer accepts all three dragged originals' 20 | Out-Null
    Check 'Native multi-selection drag-out copies files and a folder into another Explorer window' $true
    Check 'Dragged text is the original content' ([IO.File]::ReadAllText((Join-Path $targetDir 'A-测试.txt')) -ceq 'Clothesline native fixture original')
    $beforeTakeDown = (Read-Database).shelf.Count
    Check 'Normal drag-out retains every shelf membership' ($beforeTakeDown -eq (3 + [int](-not $CompanionOnly)))
    Check 'Source file and folder child remain at their original paths and contents' (([IO.File]::ReadAllText((Join-Path $sourceDir 'A-测试.txt')) -ceq 'Clothesline native fixture original') -and ([IO.File]::ReadAllText((Join-Path $sourceDir 'C-folder\child.txt')) -ceq 'Folder child stays at its source'))

    Show-Shelf
    $folderItem=$originalItems | Where-Object type -eq 'folder' | Select-Object -First 1
    $folderBox=(Find-Card $folderItem.id).Current.BoundingRectangle
    $folderX=$folderBox.Left+$folderBox.Width/2; $folderY=$folderBox.Top+$folderBox.Height/2
    [ClotheslineNativeInput]::SetCursorPos([int]$folderX,[int]$folderY) | Out-Null
    Native-Point $folderX $folderY ([IntPtr]::Zero) $shelfProcess.Id
    # Keep both clicks at one physical point and inside Windows' double-click time.
    foreach($click in 1..2) {
        [ClotheslineNativeInput]::Mouse(2); Start-Sleep -Milliseconds 35
        [ClotheslineNativeInput]::Mouse(4); Start-Sleep -Milliseconds 80
    }
    $openedFolderWindow=Wait-For {
        foreach($w in @($shell.Windows())) {
            try { if($w.LocationURL -and ([Uri]$w.LocationURL).LocalPath -eq $folderItem.target) { return $w } } catch { }
        }
    } 'double-click folder opens its original location in Explorer' 10
    Check 'Double-clicking a folder card opens the original folder through Windows' ($null -ne $openedFolderWindow)
    $openedFolderWindow.Quit(); $openedFolderWindow=$null

    [ClotheslineNativeInput]::SetCursorPos([int]$targetX,[int]$targetY) | Out-Null
    Wait-For { -not (Shelf-IsVisible) } 'mouse-away delayed auto-hide' 8 | Out-Null
    Check 'Shelf automatically hides after the pointer leaves' $true
    [ClotheslineNativeInput]::SetCursorPos([int]($screen.Left+$screen.Width/2),$screen.Top+1) | Out-Null
    Wait-For { Shelf-IsVisible } 'ordinary top-edge hover reveal' 6 | Out-Null
    Check 'Ordinary top-edge hover reveals the shelf' $true
    Shelf-Command @('--hide')
    [ClotheslineNativeInput]::SetCursorPos([int]$targetX,[int]$targetY) | Out-Null
    Check 'Configured test hotkey registers without changing the user library hotkey' ((Get-Content -LiteralPath (Join-Path $dataDir 'clothesline.log') -Raw -Encoding utf8).Contains('注册全局快捷键：Ctrl+Alt+Shift+F24'))
    foreach($k in [uint16[]]@(17,18,16)) { [ClotheslineNativeInput]::Key($k,$false) }
    [ClotheslineNativeInput]::Key(135,$false); [ClotheslineNativeInput]::Key(135,$true)
    foreach($k in [uint16[]]@(16,18,17)) { [ClotheslineNativeInput]::Key($k,$true) }
    Wait-For { Shelf-IsVisible } 'configured global shortcut opens shelf' 6 | Out-Null
    Check 'Configured global shortcut reveals the shelf across applications' $true

    Shelf-Command @('--mount','https://example.invalid/clothesline-native-fixture')
    $state = Wait-ShelfCount ($beforeTakeDown+1)
    Check 'Unified mount entry accepts an HTTP/HTTPS URL' (@($state.shelf | Where-Object type -eq 'url').Count -eq 1)
    Read-Database 'associate' | Out-Null
    Start-Sleep -Milliseconds 1200
    Show-Shelf
    $removeId = $originalItems[0].id
    Click-Native (Find-Card $removeId) $shelfProcess.Id $true
    $takeDown = Wait-For { Find-OwnedPopup $shelfProcess.Id 'ClotheslineUnmountMenu' } 'take-down menu'
    Invoke-Control $takeDown
    $state = Wait-ShelfCount $beforeTakeDown
    Check 'Take down removes only shelf membership and retains Item plus other project relation' ((@($state.shelf | Where-Object id -eq $removeId).Count -eq 0) -and (@($state.items | Where-Object id -eq $removeId).Count -eq 1) -and ($state.other -contains $removeId))
    Check 'Take down leaves the original file/folder on disk' (Test-Path -LiteralPath $originalItems[0].target)

    # Only a generated fixture is deleted, to model an externally invalidated reference.
    $missing = $originalItems | Where-Object { $_.id -ne $removeId -and $_.type -eq 'file' } | Select-Object -First 1
    if ($missing) {
        $resolved = [IO.Path]::GetFullPath($missing.target)
        if (-not $resolved.StartsWith($fixture+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid fixture path; refusing missing-reference mutation.' }
        Remove-Item -LiteralPath $resolved
        Show-Shelf
        Wait-For { $c=Find-Card $missing.id; if ($c.Current.HelpText -match 'missing|不存在|失效|找不到') {$true} } 'missing-path card state' 12 | Out-Null
        Check 'Missing fixture path is represented safely without dropping its database reference' (@((Read-Database).shelf | Where-Object id -eq $missing.id).Count -eq 1)
    }

    $oldPid = $shelfProcess.Id
    Shelf-Command @('--show')
    Check 'A second invocation forwards to the original companion instance' (-not $shelfProcess.HasExited)
    $expectedIds = @((Read-Database).shelf.id | Sort-Object)
    Shelf-Command @('--quit')
    Check 'Companion quit releases its native window and process' ($shelfProcess.WaitForExit(10000))
    $restartArguments=@('--data-dir',('"'+$dataDir+'"'),'--show')
    if($mainProcess) { $restartArguments += @('--parent-pid',$mainProcess.Id) }
    $shelfProcess = Start-Process -FilePath $ShelfExecutable -ArgumentList $restartArguments -WindowStyle Hidden -PassThru
    $shelfRoot = Wait-For { Find-ProcessWindow $shelfProcess.Id 'ClotheslineWindow' } 'restarted companion window' 20
    $state = Wait-ShelfCount $expectedIds.Count
    Check 'Restart restores the same mounted resource IDs' ((@($state.shelf.id | Sort-Object) -join '|') -ceq ($expectedIds -join '|'))
    Check 'SQLite integrity and foreign-key checks pass after native operations' ($state.integrity -eq 'ok' -and $state.foreign_keys -eq 0)
    if($mainProcess) {
        Stop-Process -Id $mainProcess.Id -Force
        Check 'Companion exits after its owning resource-library process ends' ($shelfProcess.WaitForExit(12000))
    } else {
        Shelf-Command @('--quit')
        Check 'Restarted companion quits cleanly' ($shelfProcess.WaitForExit(10000))
    }
    $hotkeyReleased=[ClotheslineNativeInput]::RegisterHotKey([IntPtr]::Zero,4242,7,135)
    try { Check 'Companion exit releases its global shortcut registration' $hotkeyReleased }
    finally { if($hotkeyReleased) { [ClotheslineNativeInput]::UnregisterHotKey([IntPtr]::Zero,4242) | Out-Null } }
    $record.final_state = $state
    $record.result = 'passed'
}
catch {
    $record.result = 'failed'
    $record.error = $_.Exception.Message
    $record.error_position = $_.InvocationInfo.PositionMessage
    try { $record.failure_state = Read-Database } catch { }
    try { $record.failure_phase = $shelfRoot.Current.ItemStatus } catch { }
}
finally {
    try { Cancel-Drag } catch { }
    foreach ($key in [uint16[]]@(16,17,18)) { try { [ClotheslineNativeInput]::Key($key,$true) } catch { } }
    if ($shelfProcess) {
        try { if (-not $shelfProcess.HasExited) { Shelf-Command @('--quit'); $shelfProcess.WaitForExit(5000) | Out-Null } } catch { }
        try { if (-not $shelfProcess.HasExited) { Stop-Process -Id $shelfProcess.Id -Force } } catch { }
    }
    if ($mainProcess) { try { if (-not $mainProcess.HasExited) { Stop-Process -Id $mainProcess.Id -Force } } catch { } }
    foreach ($window in @($sourceWindow,$targetWindow,$openedFolderWindow)) {
        if ($window) {
            try {
                $path=([Uri]$window.LocationURL).LocalPath
                if ($path -eq $sourceDir -or $path -eq $targetDir -or $path -eq (Join-Path $sourceDir 'C-folder')) { $window.Quit() }
            } catch { }
        }
    }
    [ClotheslineNativeInput]::SetCursorPos($initialCursor.X,$initialCursor.Y) | Out-Null
    foreach ($otherHandle in $temporarilyHiddenShelves) { [ClotheslineNativeInput]::ShowWindow($otherHandle,8) | Out-Null }
    if ($initialForeground -ne [IntPtr]::Zero) { [ClotheslineNativeInput]::SetForegroundWindow($initialForeground) | Out-Null }
    if (Test-Path -LiteralPath (Join-Path $dataDir 'clothesline.log')) { Copy-Item -LiteralPath (Join-Path $dataDir 'clothesline.log') -Destination (Join-Path $EvidenceDirectory 'clothesline.log') }
    $record | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'result.json') -Encoding utf8
}
$record | ConvertTo-Json -Depth 10
if ($record.result -ne 'passed') { exit 1 }
