# Import the shared female smallclothes and active skin materials from the local Bibo+ base package.
function Install-BiboBody {
    param(
        [Parameter(Mandatory)][string]$Package,
        [Parameter(Mandatory)][string]$Destination,
        [string]$RequiredSkin
    )
    $ErrorActionPreference = 'Stop'
    if (Test-Path -LiteralPath $Destination) { throw 'The body destination must be a new folder.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead((Get-Item -LiteralPath $Package).FullName)
    try {
        $entries = @{}
        foreach ($entry in $zip.Entries) { $entries[$entry.FullName.Replace('\', '/')] = $entry }

        function Read-ModJson($entry) {
            $reader = [IO.StreamReader]::new($entry.Open())
            try { return ($reader.ReadToEnd() | ConvertFrom-Json) } finally { $reader.Dispose() }
        }
        if (!$entries['meta.json']) { throw 'Choose the Bibo+ Base Install .pmp from the Bibo+ release page.' }
        $meta = Read-ModJson $entries['meta.json']
        $groups = $meta.Groups
        if (!$groups) {
            $groups = foreach ($key in ($entries.Keys | Where-Object { $_ -match '^group_[^/]+\.json$' } | Sort-Object)) {
                Read-ModJson $entries[$key]
            }
        }
        $base = $meta.DefaultData
        if (!$base -and $entries['default_mod.json']) { $base = Read-ModJson $entries['default_mod.json'] }
        $files = @{}
        function Add-ModFiles($part) {
            if ($part -and $part.Files) {
                foreach ($file in $part.Files.PSObject.Properties) {
                    $files[$file.Name.Replace('\', '/')] = $entries[$file.Value.Replace('\', '/')]
                }
            }
        }
        Add-ModFiles $base
        $smallclothes = @{
            'Breasts - Small Clothes' = 'SFW Bra - Medium'
            'Bottoms - Small Clothes' = 'SFW Undies - Medium'
        }
        $selected = @{}
        foreach ($group in ($groups | Sort-Object { [int]$_.Priority })) {
            if ($smallclothes.ContainsKey($group.Name)) {
                $option = $group.Options | Where-Object Name -eq $smallclothes[$group.Name] | Select-Object -First 1
                if ($option) { $selected[$group.Name] = $option }
                continue
            }
            $setting = [int]$group.DefaultSettings
            for ($i = 0; $i -lt $group.Options.Count; $i++) {
                if (($group.Type -eq 'Single' -and $i -eq $setting) -or
                    ($group.Type -eq 'Multi' -and ($setting -band (1 -shl $i)))) {
                    Add-ModFiles $group.Options[$i]
                }
            }
        }
        if ($selected.Count -ne 2) { throw 'This importer needs a Bibo+ base package with the Medium bra and underwear options.' }
        foreach ($option in $selected.Values) { Add-ModFiles $option }

        # All output names are fixed here or restricted to game paths in a model or material.
        function Write-BodyFile([string]$name) {
            if ($name -cnotmatch '^chara/(?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+\.(?:mdl|mtrl|tex)$') {
                throw 'Invalid body asset path.'
            }
            $entry = $files[$name]
            if (!$entry) { throw "The Bibo+ package is missing $name." }
            $out = Join-Path $Destination $name
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($out))
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $out)
            return $out
        }
        $materialPaths = @{}
        # A shared c0201 model can use a different skin on Highlander, Raen, Xaela, Viera or Hrothgar. Roegadyn use the one of Highlanders.
        # Keep each complete pair together. Older or customised packages may omit a pair.
        function Add-SkinPair($id, $variant) {
            $race = $id.Substring(0, 5)
            $body = $id.Substring(5)
            $prefix = "chara/human/$race/obj/body/$body/material/$variant/mt_$id"
            $a = "${prefix}_a.mtrl"
            $bibo = "${prefix}_bibo.mtrl"
            if ($files[$a] -and $files[$bibo]) {
                $materialPaths[$a] = $true
                $materialPaths[$bibo] = $true
            }
        }
        foreach ($id in 'c0401b0001', 'c1401b0001', 'c1401b0101', 'c1801b0001') {
            Add-SkinPair $id 'v0001'
        }
        # Each Hrothgar fur pattern has its own mask.
        foreach ($variant in 'v0001', 'v0002', 'v0003', 'v0004', 'v0005') {
            Add-SkinPair 'c1601b0001' $variant
        }
        # An upgrade that cannot add the missing skin needs no files on disk.
        if ($RequiredSkin -and !$materialPaths.ContainsKey($RequiredSkin)) { return }

        $skin = 'chara/human/c0201/obj/body/b0001/material/v0001'
        $equipment = 'chara/equipment/e0000'
        $materialPaths["$skin/mt_c0201b0001_a.mtrl"] = $true
        foreach ($slot in @('top', 'dwn', 'glv', 'sho')) {
            $model = Write-BodyFile "$equipment/model/c0201e0000_${slot}.mdl"
            $raw = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($model))
            foreach ($m in [regex]::Matches($raw, '/mt_[A-Za-z0-9_]+\.mtrl')) {
                $folder = if ($m.Value -like '/mt_c0201b0001_*') { $skin } else { "$equipment/material/v0001" }
                $materialPaths[$folder + $m.Value] = $true
            }
        }
        if (!$materialPaths.ContainsKey("$skin/mt_c0201b0001_bibo.mtrl")) { throw 'The selected body models do not use the Bibo+ skin.' }

        $textures = @{}
        foreach ($name in $materialPaths.Keys) {
            $material = Write-BodyFile $name
            $raw = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($material))
            foreach ($m in [regex]::Matches($raw, 'chara/[A-Za-z0-9_/-]+\.tex')) {
                # The stock benchmark supplies shared textures that the mod does not replace.
                if ($files.ContainsKey($m.Value) -or $m.Value -like 'chara/bibo*') { $textures[$m.Value] = $true }
            }
        }
        foreach ($name in $textures.Keys) { [void](Write-BodyFile $name) }
    } finally { $zip.Dispose() }
}
