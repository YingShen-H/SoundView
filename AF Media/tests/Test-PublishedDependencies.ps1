#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ExecutablePath,
    [Parameter(Mandatory)][string]$HostModelPath
)
$ErrorActionPreference = 'Stop'
Add-Type -Path (Resolve-Path -LiteralPath $HostModelPath).Path
$executable = (Resolve-Path -LiteralPath $ExecutablePath).Path
$headerOffset = [long]0
if (-not [Microsoft.NET.HostModel.Bundle.Bundler]::IsBundle($executable, [ref]$headerOffset)) {
    throw "Not a .NET single-file bundle: $executable"
}

# Read the format written by the official .NET HostModel, without executing the app.
# https://github.com/dotnet/runtime/blob/main/src/installer/managed/Microsoft.NET.HostModel/Bundle/Manifest.cs
# https://github.com/dotnet/runtime/blob/main/src/installer/managed/Microsoft.NET.HostModel/Bundle/FileEntry.cs
$stream = [IO.File]::OpenRead($executable)
$reader = [IO.BinaryReader]::new($stream)
try {
    $stream.Position = $headerOffset
    $major = $reader.ReadUInt32()
    $minor = $reader.ReadUInt32()
    if ($major -notin @(2, 6) -or $minor -ne 0) { throw "Unsupported bundle format: $major.$minor" }
    $count = $reader.ReadInt32()
    if ($count -le 0 -or $count -gt 100000) { throw "Invalid bundle entry count: $count" }
    $null = $reader.ReadString() # extraction identity
    $null = $reader.ReadInt64() # deps location is also described by its file entry
    $null = $reader.ReadInt64()
    $null = $reader.ReadInt64() # runtime config location
    $null = $reader.ReadInt64()
    $null = $reader.ReadUInt64() # header flags
    $entries = @{}
    for ($index = 0; $index -lt $count; $index++) {
        $offset = $reader.ReadInt64()
        $size = $reader.ReadInt64()
        $compressedSize = if ($major -ge 6) { $reader.ReadInt64() } else { [long]0 }
        $type = $reader.ReadByte()
        $path = $reader.ReadString()
        if ($entries.ContainsKey($path)) { throw "Duplicate bundle entry: $path" }
        $storedSize = if ($compressedSize -gt 0) { $compressedSize } else { $size }
        if ($offset -lt 0 -or $size -lt 0 -or $storedSize -lt 0 -or $offset -gt $stream.Length - $storedSize) {
            throw "Invalid bounds for bundle entry: $path"
        }
        $entries[$path] = [pscustomobject]@{ Offset = $offset; Size = $size; CompressedSize = $compressedSize; Type = $type }
    }
    $deps = $entries['AF Media.deps.json']
    if (-not $deps) { throw 'AF Media.deps.json is absent from the published bundle.' }
    if ($deps.Size -gt 16MB) { throw 'The embedded dependency manifest is unexpectedly large.' }
    $stream.Position = $deps.Offset
    $bytes = $reader.ReadBytes([int]$(if ($deps.CompressedSize -gt 0) { $deps.CompressedSize } else { $deps.Size }))
    if ($deps.CompressedSize -gt 0) {
        $compressed = [IO.MemoryStream]::new($bytes, $false)
        $inflater = [IO.Compression.DeflateStream]::new($compressed, [IO.Compression.CompressionMode]::Decompress)
        $plain = [IO.MemoryStream]::new()
        try { $inflater.CopyTo($plain); $bytes = $plain.ToArray() }
        finally { $plain.Dispose(); $inflater.Dispose(); $compressed.Dispose() }
    }
    if ($bytes.LongLength -ne $deps.Size) { throw 'The embedded dependency manifest is truncated.' }
    $manifest = [Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json -AsHashtable
} finally { $reader.Dispose(); $stream.Dispose() }

$target = $manifest.targets[$manifest.runtimeTarget.name]
if (-not $target) { throw 'The published runtime dependency target is absent.' }
if (@($entries.Keys | Where-Object { [IO.Path]::GetFileName($_) -eq 'ChineseConverter.dll' }).Count -gt 0 -or
    @($manifest.libraries.Keys | Where-Object { $_ -like 'CHTCHSConv/*' }).Count -gt 0) {
    throw 'The published bundle must not contain the unverified CHTCHSConv/ChineseConverter dependency.'
}
$root = @($target.Keys | Where-Object { $target[$_].runtime -and $target[$_].runtime.ContainsKey('AF Media.dll') })
if ($root.Count -ne 1) { throw 'The published AF Media root library is ambiguous or absent.' }
$reachable = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$pending = [Collections.Generic.Queue[string]]::new()
$pending.Enqueue($root[0])
while ($pending.Count -gt 0) {
    $key = $pending.Dequeue()
    if (-not $reachable.Add($key)) { continue }
    $library = $target[$key]
    if (-not $library) { throw "Unresolved runtime dependency: $key" }
    foreach ($id in $library.dependencies.Keys) { $pending.Enqueue($id + '/' + $library.dependencies[$id]) }
}
$requiredAssemblies = @(
    'AF Media.Components.dll', 'AF Media.Components.Wpf.dll', 'AF Media.Core.dll',
    'AF Media.Layout.dll', 'AF Media.LayoutEditor.Wpf.dll', 'AF Media.Platform.Windows.dll',
    'Lyricify.Lyrics.Helper.dll'
)
foreach ($assembly in $requiredAssemblies) {
    if (-not $entries.ContainsKey($assembly)) { throw "Required runtime assembly is absent from the bundle: $assembly" }
    $owners = @($target.Keys | Where-Object {
        $runtime = $target[$_].runtime
        $runtime -and @($runtime.Keys | Where-Object { [IO.Path]::GetFileName($_) -eq $assembly }).Count -gt 0
    })
    # PackageId and AssemblyName can differ. The SDK can emit both a project
    # library and a direct-reference alias for the same assembly.
    if (@($owners | Where-Object { $reachable.Contains($_) }).Count -eq 0) {
        throw "Required runtime assembly is unreachable from AF Media: $assembly"
    }
}
Write-Host "Published dependency graph and bundle passed: $($requiredAssemblies.Count) required assemblies; $executable"
