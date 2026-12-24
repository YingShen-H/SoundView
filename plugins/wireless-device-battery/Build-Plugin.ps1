# Builds the external plugin from a pinned BatteryHub checkout. Does not install it.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BatteryHubRepository,
    [switch]$PackageOnly
)
$ErrorActionPreference = 'Stop'
$revision = '2137a340ff11eed3028332d1a55cd2fdfa0ade3e'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$upstream = (Resolve-Path -LiteralPath $BatteryHubRepository).Path
$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'plugin.json') -Raw | ConvertFrom-Json
$build = Join-Path $root ('artifacts/battery-plugin-' + [guid]::NewGuid().ToString('N').Substring(0,8))
$src = Join-Path $build 'src'
$package = Join-Path $build 'package'
$cargo = (Get-Command cargo -ErrorAction SilentlyContinue).Source
if (!$cargo) { $cargo = Join-Path $env:USERPROFILE '.cargo/bin/cargo.exe' }
if (!(Test-Path -LiteralPath $cargo)) { throw 'Rust with Cargo is required.' }
New-Item -ItemType Directory -Path $package -Force | Out-Null
$archive = Join-Path $build 'upstream.zip'
& git -C $upstream archive --format=zip --output=$archive $revision
if ($LASTEXITCODE) { throw "Cannot export BatteryHub $revision" }
Expand-Archive -LiteralPath $archive -DestinationPath $src
function Replace-SourceText([string]$File, [string]$Before, [string]$After) {
    $path = Join-Path $src $File
    $text = [IO.File]::ReadAllText($path).ReplaceLineEndings([string][char]10)
    $marker = $Before.ReplaceLineEndings([string][char]10)
    if (!$text.Contains($marker)) { throw "Missing BatteryHub source marker: $File" }
    [IO.File]::WriteAllText($path, $text.Replace($marker, $After))
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'soundview_plugin.rs') -Destination (Join-Path $src 'src/bin/soundview_plugin.rs')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'bs2pro.rs') -Destination (Join-Path $src 'src/bin/bs2pro.rs')
Add-Content -LiteralPath (Join-Path $src 'Cargo.toml') -Value @'

[[bin]]
name = "SoundView"
path = "src/bin/soundview_plugin.rs"
'@
# BatteryHub 1.0.1 only removes case-sensitive key prefixes; ignored device
# identities are case-insensitive and must stop at the component separator.
Replace-SourceText 'src/history.rs' @'
        let part = format!("{key}#");
        let before = self.devices.len();
        self.devices.retain(|k, _| k != key && !k.starts_with(&part));
'@ @'
        let before = self.devices.len();
        self.devices.retain(|candidate, _| {
            let same_identity = candidate.eq_ignore_ascii_case(key)
                || candidate.get(..key.len()).is_some_and(|prefix| prefix.eq_ignore_ascii_case(key))
                    && candidate.get(key.len()..).is_some_and(|suffix| suffix.starts_with('#'));
            let before_join_backup = candidate.strip_suffix("#before").is_some_and(|base| {
                base.eq_ignore_ascii_case(key)
                    || base.get(..key.len()).is_some_and(|prefix| prefix.eq_ignore_ascii_case(key))
                        && base.get(key.len()..).is_some_and(|suffix| suffix.starts_with('#'))
            });
            !same_identity && !before_join_backup
        });
'@
Replace-SourceText 'src/history.rs' @'
        assert!(!h.remove("pods"));
    }
}
'@ @'
        assert!(!h.remove("pods"));
    }

    #[test]
    fn remove_erases_join_backups_but_keeps_similarly_named_devices() {
        let mut h = History::default();
        for k in ["mouse", "mouse#before", "mouse#L", "mouse#L#before", "mouse-old", "mouse-old#before", "keyboard"] {
            h.record(k, 1000, 50, false, false, 900);
        }
        assert!(h.remove("MOUSE"));
        let mut left: Vec<&String> = h.keys().collect();
        left.sort();
        assert_eq!(left, ["keyboard", "mouse-old", "mouse-old#before"]);
    }
}
'@
# 仅在导出的上游副本中接入插件驱动，完整扫描与快速扫描共用识别逻辑。
foreach ($driver in 'lofree','flydigi_v1','xiberia_actions','receiver_identity') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "$driver.rs") -Destination (Join-Path $src "src/drivers/$driver.rs")
}
Replace-SourceText 'src/drivers/mod.rs' 'pub mod sonix;' @'
pub mod sonix;
pub mod lofree;
mod flydigi_v1;
mod xiberia_actions;
pub mod receiver_identity;
'@
Replace-SourceText 'src/device.rs' '    drivers::sonix::poll(&mut ctx);' @'
    drivers::sonix::poll(&mut ctx);
    drivers::lofree::poll(&mut ctx);
'@
Replace-SourceText 'src/device.rs' @'
    drivers::generic::poll(&mut ctx);
    ctx.out
'@ @'
    drivers::generic::poll(&mut ctx);
    drivers::receiver_identity::poll(&mut ctx);
    ctx.out
'@
Replace-SourceText 'src/device.rs' '    drivers::xinput::poll(&mut ctx);' @'
    drivers::xinput::poll(&mut ctx);
    drivers::receiver_identity::poll(&mut ctx);
'@
# A sleeping receiver slot reports the paired serial, even when the mouse does not reply.
# The standalone taskbar app deliberately uses a slot key. Only the plugin uses the unit key here.
Replace-SourceText 'src/drivers/logitech.rs' @'
            // It keeps the slot key: under the unit key the app would remove the device instead of
            // showing it asleep (issue #586).
'@ @'
            if let Some(serial) = slot.and_then(|sl| sl.serial) {
                s.key = format!("logi:unit:{serial:08X}");
            }
'@
# The resource description and the upstream helper's lookup must match.
$upstreamDescription = '"BatteryHub - battery levels of wireless devices"'
$pluginDescription = '"SoundView Wireless Battery Plugin"'
Replace-SourceText 'build.rs' ($upstreamDescription + ', None') ($pluginDescription + ', Some("SoundView.exe")')
Replace-SourceText 'src/cpuhelper.rs' $upstreamDescription $pluginDescription
Replace-SourceText 'res/resources.rs' '"BatteryHub"' '"SoundView"'
Copy-Item -LiteralPath (Join-Path $root 'src/SoundView/icon.ico') -Destination (Join-Path $src 'res/batteryhub.ico') -Force
[IO.File]::WriteAllText((Join-Path $src 'VERSION'), $manifest.version)
Push-Location -LiteralPath $src
try {
    & $cargo test --locked --release --lib -- drivers::lofree:: drivers::flydigi drivers::xiberia drivers::receiver_identity:: | Out-Host
    if ($LASTEXITCODE) { throw '无线接收器驱动测试失败。' }
    & $cargo test --locked --release --bin SoundView | Out-Host
    if ($LASTEXITCODE) { throw 'Battery plugin tests failed.' }
    & $cargo build --locked --release --bin SoundView | Out-Host
    if ($LASTEXITCODE) { throw 'Battery plugin build failed.' }
    Copy-Item -LiteralPath 'target/release/SoundView.exe' -Destination $package
} finally { Pop-Location }
foreach ($name in 'plugin.json','LICENSE-GPL-3.0.txt','README.md') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $package
}
# 安装包直接取本次构建的文件夹；独立导入仍使用原来的 ZIP。
if ($PackageOnly) { return $package }
$zip = Join-Path $build 'wireless-device-battery-plugin.zip'
Compress-Archive -LiteralPath (Get-ChildItem -LiteralPath $package -File).FullName -DestinationPath $zip
Write-Output $zip
