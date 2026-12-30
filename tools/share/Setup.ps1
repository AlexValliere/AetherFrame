#requires -Version 5.1
param(
    [string] $Benchmark,
    [string] $Game,
    [string] $BodyPackage,
    [switch] $UseGameBody
)

$ErrorActionPreference = 'Stop'
$package = $PSScriptRoot
$benchmarkDir = Join-Path $package 'benchmark'
$marker = Join-Path $benchmarkDir '.aetherframe-setup-v1'
$settingsFile = Join-Path $package 'library/studio.json'

function Find-GameData([string] $folder) {
    foreach ($candidate in $folder, (Join-Path $folder 'sqpack'), (Join-Path $folder 'game/sqpack')) {
        if ((Test-Path -LiteralPath (Join-Path $candidate 'ffxiv/0a0000.win32.index') -PathType Leaf) -and
            (Test-Path -LiteralPath (Join-Path $candidate 'ffxiv/040000.win32.dat0') -PathType Leaf)) {
            return (Get-Item -LiteralPath $candidate).FullName
        }
    }
    throw 'The selected folder has no installed FFXIV game data. Select the live game installation or its game/sqpack folder.'
}

function Select-SetupInputs([bool] $needBenchmark, [bool] $needGame, [bool] $offerBody) {
    Add-Type -AssemblyName System.Windows.Forms
    [Windows.Forms.Application]::EnableVisualStyles()
    $form = New-Object Windows.Forms.Form
    try {
        $form.Text = 'AetherFrame Setup'
        $form.StartPosition = 'CenterScreen'
        $form.FormBorderStyle = 'FixedDialog'
        $form.MaximizeBox = $false
        $form.AutoScaleMode = 'Font'
        $form.Font = New-Object Drawing.Font('Segoe UI', 10)
        $fields = @{}
        $top = 16
        foreach ($item in @(
            @{ Key = 'Benchmark'; Label = 'Dawntrail benchmark v1.1 ZIP'; Show = $needBenchmark },
            @{ Key = 'Game'; Label = 'Installed FINAL FANTASY XIV folder'; Show = $needGame },
            @{ Key = 'BodyPackage'; Label = 'Bibo+ base package .pmp (optional)'; Show = $offerBody }
        )) {
            if (-not $item.Show) { continue }
            $label = New-Object Windows.Forms.Label
            $label.Text = $item.Label
            $label.SetBounds(18, $top, 570, 25)
            $box = New-Object Windows.Forms.TextBox
            $box.Name = $item.Key
            $box.SetBounds(18, ($top + 25), 451, 29)
            $fields[$item.Key] = $box
            $browse = New-Object Windows.Forms.Button
            $browse.Name = 'Browse' + $item.Key
            $browse.Text = 'Browse...'
            $browse.Tag = $item.Key
            $browse.SetBounds(478, ($top + 23), 102, 30)
            $browse.Add_Click({
                param($sender, $eventArgs)
                $key = $sender.Tag
                if ($key -eq 'Game') {
                    $dialog = New-Object Windows.Forms.FolderBrowserDialog
                    $dialog.Description = 'Choose the installed FINAL FANTASY XIV folder, its game folder or its sqpack folder.'
                    $dialog.ShowNewFolderButton = $false
                } else {
                    $dialog = New-Object Windows.Forms.OpenFileDialog
                    $dialog.RestoreDirectory = $true
                    if ($key -eq 'Benchmark') {
                        $dialog.Title = 'Select the original Dawntrail benchmark v1.1 ZIP'
                        $dialog.Filter = 'Benchmark ZIP (*.zip)|*.zip'
                    } else {
                        $dialog.Title = 'Select the Bibo+ base package'
                        $dialog.Filter = 'Penumbra package (*.pmp)|*.pmp'
                    }
                }
                try {
                    if ($dialog.ShowDialog($form) -eq 'OK') {
                        $fields[$key].Text = if ($key -eq 'Game') { $dialog.SelectedPath } else { $dialog.FileName }
                    }
                } finally { $dialog.Dispose() }
            })
            $form.Controls.AddRange(@($label, $box, $browse))
            $top += 70
        }

        $status = New-Object Windows.Forms.Label
        $status.Name = 'Status'
        $status.SetBounds(18, $top, 562, 51)
        $install = New-Object Windows.Forms.Button
        $install.Name = 'Install'
        $install.Text = 'Install'
        $install.SetBounds(478, ($top + 52), 102, 32)
        $form.Controls.AddRange(@($status, $install))
        $form.AcceptButton = $install
        $form.ClientSize = New-Object Drawing.Size(598, ($top + 99))
        $updatePrompt = {
            $install.Enabled = $false
            if ($needBenchmark -and -not $fields.Benchmark.Text.Trim()) {
                $status.Text = 'Choose the original benchmark ZIP, or paste its path above.'
            } elseif ($needGame -and -not $fields.Game.Text.Trim()) {
                $status.Text = 'Next, browse to your installed FINAL FANTASY XIV folder or paste its path above.'
            } else {
                $install.Enabled = $true
                $status.Text = if ($offerBody -and -not $fields.BodyPackage.Text.Trim()) {
                    'Choose Bibo+ for the Medium body, or click Install to use the game body.'
                } else { 'Click Install to start. Progress will appear in the setup console.' }
            }
        }
        foreach ($field in $fields.Values) { $field.Add_TextChanged($updatePrompt) }
        & $updatePrompt
        $install.Add_Click({
            try {
                foreach ($field in $fields.Values) { $field.Text = $field.Text.Trim().Trim('"') }
                if ($needBenchmark -and -not (Test-Path -LiteralPath $fields.Benchmark.Text)) {
                    throw 'The benchmark path does not exist. Choose the v1.1 ZIP or its extracted folder.'
                }
                if ($needGame) { $null = Find-GameData $fields.Game.Text }
                if ($offerBody -and $fields.BodyPackage.Text -and -not (Test-Path -LiteralPath $fields.BodyPackage.Text -PathType Leaf)) {
                    throw 'The Bibo+ package could not be found. Choose its .pmp file or leave the field empty.'
                }
                $form.DialogResult = 'OK'
            } catch { $status.Text = $_.Exception.Message }
        })
        $form.Add_Shown({ $form.Activate() })
        if ($form.ShowDialog() -ne 'OK') { throw 'Setup cancelled.' }
        $chosen = @{}
        foreach ($key in $fields.Keys) { $chosen[$key] = $fields[$key].Text }
        return $chosen
    } finally { $form.Dispose() }
}

function Copy-Benchmark([string] $source, [string] $destination) {
    $original = Get-Item -LiteralPath $source
    $archive = $null
    try {
        if (-not $original.PSIsContainer) {
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            $archive = [IO.Compression.ZipFile]::OpenRead($original.FullName)
            $exe = 'game/ffxiv_dx11.exe'
            $entries = @{}
            foreach ($entry in $archive.Entries) { $entries[$entry.FullName.Replace('\', '/')] = $entry }
            $executables = @($entries.Keys | Where-Object { $_ -match '(^|/)game/ffxiv_dx11\.exe$' })
            if ($executables.Count -ne 1) { throw 'Select the original Dawntrail benchmark v1.1 ZIP.' }
            $prefix = $executables[0].Substring(0, $executables[0].Length - $exe.Length)
        }
        $manifest = @(Get-Content -LiteralPath (Join-Path $package 'benchmark-v11.sha256'))
        $copied = 0
        foreach ($line in $manifest) {
            if ($line -notmatch '^([a-f0-9]{64})  (game/(?:sqpack/(?:ffxiv|ex5)/[0-9a-f]{6}\.win32\.(?:index2|dat[01])|ffxiv_dx11\.exe|GraphAdapterDesc\.exe|nvngx_dlss\.dll))$') {
                throw 'The benchmark file list is invalid. Extract the AetherFrame ZIP again.'
            }
            $expected = $Matches[1]
            $relative = $Matches[2]
            $copied++
            Write-Host "[$copied/$($manifest.Count)] Copying and checking $relative"
            $out = Join-Path $destination $relative
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($out)) | Out-Null
            if ($archive) {
                $entry = $entries[$prefix + $relative]
                if (-not $entry) { throw "Benchmark file missing: $relative" }
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $out)
            } else {
                [IO.File]::Copy((Join-Path $original.FullName $relative), $out)
            }
            if ((Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash -ne $expected) {
                throw "The benchmark file $relative differs from the original v1.1 release. Select a fresh stock copy."
            }
        }
    } finally { if ($archive) { $archive.Dispose() } }
}

try {
    if ($BodyPackage -and $UseGameBody) { throw 'Choose either -BodyPackage or -UseGameBody.' }
    foreach ($name in 'AetherFrame.exe', 'runtime/dinput8.dll', 'runtime/skin.bin') {
        if (-not (Test-Path -LiteralPath (Join-Path $package $name) -PathType Leaf)) {
            throw "This folder has no $name. Extract the whole ZIP of a release, not of the source, and run Setup.cmd there. If a virus scanner took the file, extract the ZIP again."
        }
    }
    $alreadyInstalled = Test-Path -LiteralPath $marker -PathType Leaf
    if ((Test-Path -LiteralPath $benchmarkDir) -and -not $alreadyInstalled) {
        throw 'This folder already contains a benchmark. Extract the share ZIP to a new folder to set it up separately.'
    }
    $hasSettings = Test-Path -LiteralPath $settingsFile -PathType Leaf
    if ($hasSettings) {
        $saved = Get-Content -LiteralPath $settingsFile -Raw -Encoding UTF8 | ConvertFrom-Json
        try { $gameData = Find-GameData $saved.Game }
        catch { throw "The game is no longer in $($saved.Game). Open AetherFrame.exe, which asks for its folder, then run Setup.cmd again." }
    }
    $bodyDir = Join-Path $benchmarkDir 'body'
    $bundled = Join-Path $package 'runtime/BiboPlus-3.2.0.pmp'
    $hasBody = Test-Path -LiteralPath $bodyDir
    # Older importers left out some skins even when the package supplied them.
    $highlander = 'chara/human/c0401/obj/body/b0001/material/v0001/mt_c0401b0001_bibo.mtrl'
    $hrothgar = 'chara/human/c1601/obj/body/b0001/material/v0001/mt_c1601b0001_bibo.mtrl'
    $upgradeHrothgar = $false
    if ($hasBody -and ($BodyPackage -or (Test-Path -LiteralPath $bundled -PathType Leaf))) {
        # Keep the original upgrade path for copies that only have the shared skin.
        $hasBody = Test-Path -LiteralPath (Join-Path $bodyDir $highlander)
        $upgradeHrothgar = $hasBody -and -not (Test-Path -LiteralPath (Join-Path $bodyDir $hrothgar))
        if ($upgradeHrothgar) { $hasBody = $false }
    }
    if ($hasBody -and $BodyPackage) { throw 'This copy already has a body installed.' }
    $needBenchmark = -not ($alreadyInstalled -or $Benchmark)
    $needGame = -not ($hasSettings -or $Game)
    $offerBody = $false
    if (-not ($hasBody -or $BodyPackage -or $UseGameBody)) {
        if (Test-Path -LiteralPath $bundled -PathType Leaf) { $BodyPackage = $bundled }
        else { $offerBody = $true }
    }
    if ($needBenchmark -or $needGame -or $offerBody) {
        Write-Host 'Choose your inputs in the AetherFrame Setup window, then click Install.'
        $chosen = Select-SetupInputs $needBenchmark $needGame $offerBody
        if ($needBenchmark) { $Benchmark = $chosen.Benchmark }
        if ($needGame) { $Game = $chosen.Game }
        if ($offerBody) { $BodyPackage = $chosen.BodyPackage }
    }
    if (-not $hasSettings) { $gameData = Find-GameData $Game }
    # Claude looks for this file, others for AGENTS.md. It isn't part of an update, so notes of one's own can stay in it.
    $claude = Join-Path $package 'CLAUDE.md'
    if (-not (Test-Path -LiteralPath $claude)) { [IO.File]::WriteAllText($claude, "@AGENTS.md`r`n") }
    $alreadyComplete = 'Setup is already complete. Open AetherFrame.exe.'
    if ($hasSettings -and $alreadyInstalled -and -not $BodyPackage) {
        Write-Host $alreadyComplete
        exit 0
    }
    if (-not $alreadyInstalled) {
        # The benchmark copy, the prepared places, the engine and Bibo+. Windows doesn't say how much a folder in a network has.
        $free = try { [IO.DriveInfo]::new([IO.Path]::GetPathRoot($package)).AvailableFreeSpace } catch { $null }
        if ($null -ne $free -and $free -lt 5.5e9) {
            $left = ([Math]::Floor($free / 1e8) / 10).ToString('0.0', [Globalization.CultureInfo]::InvariantCulture)
            throw "Setup needs 5.5 GB of free space on drive $([IO.Path]::GetPathRoot($package).TrimEnd('\')), and $left GB are left. Make some room, then run Setup.cmd again."
        }
    }
    $stage = Join-Path $package ('.setup-' + [Guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    try {
        if ($BodyPackage) {
            if ($upgradeHrothgar) { Write-Host 'Checking for the female Hrothgar skin...' }
            else { Write-Host 'Installing Bibo+ Medium...' }
            . (Join-Path $package 'Install-Body.ps1')
            $requiredSkin = if ($upgradeHrothgar) { $hrothgar }
            Install-BiboBody -Package $BodyPackage -Destination (Join-Path $stage 'body') -RequiredSkin $requiredSkin
            if ($upgradeHrothgar -and -not (Test-Path -LiteralPath (Join-Path $stage "body/$hrothgar"))) {
                if ($PSBoundParameters['BodyPackage']) {
                    throw 'This Bibo+ package has no female Hrothgar skin. The installed body is unchanged.'
                }
                # The bundled copy adds nothing. Keep the installed body, even if settings still need saving.
                $BodyPackage = $null
                if ($hasSettings) { Write-Host $alreadyComplete; exit 0 }
            }
            if ($upgradeHrothgar -and $BodyPackage -and -not $PSBoundParameters['BodyPackage']) {
                # Only a body that came from the bundled package is replaced by it. One from the user's own package stays.
                $installed = (Get-Item -LiteralPath $bodyDir).FullName
                $own = Get-ChildItem -LiteralPath $installed -Recurse -File | Where-Object {
                    $new = Join-Path $stage ('body' + $_.FullName.Substring($installed.Length))
                    -not (Test-Path -LiteralPath $new -PathType Leaf) -or
                        (Get-FileHash -LiteralPath $new).Hash -ne (Get-FileHash -LiteralPath $_.FullName).Hash
                } | Select-Object -First 1
                if ($own) {
                    Write-Host 'The installed body is from another package and stays. To add the female Hrothgar skin, run Setup.cmd -BodyPackage with that package.'
                    $BodyPackage = $null
                    if ($hasSettings) { Write-Host $alreadyComplete; exit 0 }
                }
            }
        }
        if (-not $alreadyInstalled) {
            Write-Host 'Preparing and checking the benchmark copy (about 4.9 GB)...'
            $copy = Join-Path $stage 'benchmark'
            Copy-Benchmark $Benchmark $copy
            Write-Host 'Preparing Studio, Stripes and New Gridania...'
            & (Join-Path $package 'AetherFrame.exe') prepare-scenes $copy $gameData | Out-Host
            if ($LASTEXITCODE -ne 0) { throw 'Scene preparation failed. Check the installed game data and .NET 10 Desktop Runtime.' }
            foreach ($name in 'dinput8.dll', 'skin.bin') {
                [IO.File]::Copy((Join-Path $package "runtime/$name"), (Join-Path $copy "game/$name"))
            }
            if ($BodyPackage) { [IO.Directory]::Move((Join-Path $stage 'body'), (Join-Path $copy 'body')) }
            [IO.File]::WriteAllText((Join-Path $copy '.aetherframe-setup-v1'), '')
            [IO.Directory]::Move($copy, $benchmarkDir)
        } elseif ($BodyPackage) {
            $oldBody = Join-Path $stage 'old-body'
            if (Test-Path -LiteralPath $bodyDir) { [IO.Directory]::Move($bodyDir, $oldBody) }
            try { [IO.Directory]::Move((Join-Path $stage 'body'), $bodyDir) }
            catch {
                # The stage is deleted below, and the old body must not go with it.
                if (Test-Path -LiteralPath $oldBody) { [IO.Directory]::Move($oldBody, $bodyDir) }
                throw
            }
        }
        if (-not $hasSettings) {
            $json = [ordered]@{ Game = $gameData; Place = 'Studio' } | ConvertTo-Json
            $tempSettings = Join-Path $stage 'studio.json'
            [IO.File]::WriteAllText($tempSettings, $json)
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($settingsFile)) | Out-Null
            [IO.File]::Move($tempSettings, $settingsFile)
        }
    } finally {
        $stagedItem = Get-Item -LiteralPath $stage -Force
        if ($stagedItem.Parent.FullName -eq $package -and $stagedItem.Name -match '^\.setup-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $stagedItem.FullName -Recurse -Force
        }
    }
    Write-Host 'Setup complete. Open AetherFrame.exe.'
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
