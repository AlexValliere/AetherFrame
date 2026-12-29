# In a prepared copy with Bibo+ Medium, use an outfit with a shared female model and visible Bibo+ skin.
#   pictures.cmd out outfit.pmp --bodies Roegadyn Hrothgar --moments Idle --views front --materials Clipping
#   .\tools\TestBodyPreviews.ps1 -Folder out
param([Parameter(Mandatory)][string] $Folder)
$ErrorActionPreference = 'Stop'

$faces = @{
    'Sea Wolves' = 'c1001f0001'
    'Hellsguard' = 'c1001f0101'
    'Helions'    = 'c1601f0005'
    'The Lost'   = 'c1601f0005'
}
foreach ($clan in $faces.Keys) {
    $path = Join-Path $Folder "$clan, Idle, front, Clipping.json"
    $result = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
    $pieces = $result.Pieces
    if ($result.LeftOut -or $result.NotMeasured -or 'outfit' -notin $pieces.Name) {
        throw "$clan has an incomplete outfit or fit check."
    }
    if (-not ($pieces.Model -like "*/$($faces[$clan])_fac.mdl") -or 'hair' -notin $pieces.Name) {
        throw "Unexpected face or missing hair on $clan."
    }
    if ($faces[$clan] -like 'c1601*' -and 'tail' -notin $pieces.Name) {
        throw "Missing tail on $clan. Use an outfit that leaves the tail visible."
    }
    # The type of brows and eyes can change every triangle of their mesh. It has to be found all the same.
    if ('unknown' -in $pieces.Name -or 'brows and lashes' -notin $pieces.Name) {
        throw "A part of $clan has no name."
    }
    # A model can be named skin but excluded from measurements by its shader.
    $skin = $pieces | Where-Object Material -like '*_bibo.mtrl'
    if (-not $skin -or ($skin | Where-Object Surface -ne 'Body')) {
        throw "The fit check did not measure the Bibo+ skin on $clan."
    }
    Write-Host "$clan passed."
}
