# Regenerates Files.wxs from the contents of AMX2\bin\Release\net10.0-windows\win-x64.
# Run this whenever a NuGet package or an Icons file is added or removed.  Build
# AMX2 first (dotnet build AMX2\AMX2.csproj -c Release) so bin is populated.
#
#   pwsh AMX2Msi\Regenerate-Files.ps1

Set-Location $PSScriptRoot
$bin = Join-Path $PSScriptRoot '..\AMX2\bin\Release\net10.0-windows\win-x64'
if (-not (Test-Path $bin)) { throw "$bin not found - run dotnet build -c Release first." }
$bin = (Resolve-Path $bin).Path

# Skip files declared explicitly in Product.wxs (the EXE, appsettings.json) and symbols.
$skip = @('AMX2.exe', 'appsettings.json')
$files = Get-ChildItem $bin -File -Recurse | Where-Object {
  $_.Extension -ne '.pdb' -and
  -not ($_.DirectoryName -eq $bin -and $skip -contains $_.Name)
} | Sort-Object FullName

function Sanitize($name) { ($name -replace '[^A-Za-z0-9_]', '_') }
function StableGuid($s) {
  $sha = [System.Security.Cryptography.SHA1]::Create()
  $hash = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($s))
  $g = [byte[]]::new(16)
  [Array]::Copy($hash, 0, $g, 0, 16)
  ([System.Guid]::new($g)).ToString().ToUpper()
}

$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine('<?xml version="1.0" encoding="UTF-8"?>')
[void]$sb.AppendLine('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">')
[void]$sb.AppendLine('  <Fragment>')
[void]$sb.AppendLine('    <ComponentGroup Id="DependencyFiles">')
foreach ($f in $files) {
  $rel = $f.FullName.Substring($bin.Length).TrimStart('\')
  $sub = Split-Path $rel -Parent
  $dir = if ($sub -eq 'Icons') { 'IconsFolder' } elseif ($sub) { throw "Unexpected folder ${sub}: add a Directory for it in Product.wxs and here." } else { 'INSTALLFOLDER' }
  $safe = Sanitize $rel
  $guid = StableGuid("AMX2Setup:$rel")
  [void]$sb.AppendLine("      <Component Id=`"cmp_$safe`" Directory=`"$dir`" Guid=`"$guid`">")
  [void]$sb.AppendLine("        <File Id=`"fil_$safe`" Source=`"`$(var.AMX2.TargetDir)$rel`" KeyPath=`"yes`" />")
  [void]$sb.AppendLine('      </Component>')
}
[void]$sb.AppendLine('    </ComponentGroup>')
[void]$sb.AppendLine('  </Fragment>')
[void]$sb.AppendLine('</Wix>')

Set-Content -Path (Join-Path $PSScriptRoot 'Files.wxs') -Value $sb.ToString() -Encoding UTF8 -NoNewline
"Wrote Files.wxs: files=$($files.Count)"
