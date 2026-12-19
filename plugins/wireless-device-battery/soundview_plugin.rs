// SPDX-License-Identifier: GPL-3.0-or-later
// SoundView adapter for the separately installed BatteryHub worker.
#![cfg(windows)]
#![windows_subsystem = "windows"]

mod bs2pro;

use std::collections::{BTreeMap, BTreeSet};
use std::io::{BufRead, Write};
use std::path::{Path, PathBuf};
use std::sync::mpsc;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use batteryhub::alerts::{Pattern, Preferences, Vibration, Vibrations};
use batteryhub::device::{Missing, hid_device_present, missing_device, poll_devices};
use batteryhub::drivers::{logitech, razer};
use batteryhub::history::{History, Point, gap_limit};
use batteryhub::stats;
use batteryhub::{DeviceKind, DeviceStatus};
use windows::Win32::Foundation::{CloseHandle, HANDLE, WAIT_OBJECT_0};
use windows::Win32::System::Threading::{
    GetExitCodeProcess, OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SYNCHRONIZE,
    WaitForSingleObject,
};

const PLUGIN_ID: &str = "wireless-device-battery";
const MIN_GRACE_SEC: u64 = 150;
const DEFAULT_KEEP_ASLEEP_SEC: u64 = 24 * 3600;
const STILL_ACTIVE_CODE: u32 = 259;
const HISTORY_WINDOW_SECS: u64 = 12 * 3600;

enum Command {
    Poll { rescan: bool },
    Exit,
    SelectGear { key: String, selection: bs2pro::Selection },
    CoolerTemperature { key: String, sample: bs2pro::Temperature },
    SetDpi {
        key: String,
        slot: usize,
        value: u16,
        edit: bool,
    },
    ClearHistory {
        key: Option<String>,
    },
    ForgetDevice { key: String, request_id: Option<u64> },
    UpdateConfig(PluginConfigPatch),
}

#[derive(Clone, Debug)]
struct PluginConfig {
    interval_ms: u64,
    keep_asleep_sec: u64,
    history_enabled: bool,
    vibrate_on_low_battery: bool,
    global_threshold: i32,
    device_thresholds: BTreeMap<String, i32>,
}

impl Default for PluginConfig {
    fn default() -> Self {
        Self {
            interval_ms: 15_000,
            keep_asleep_sec: DEFAULT_KEEP_ASLEEP_SEC,
            history_enabled: true,
            vibrate_on_low_battery: false,
            global_threshold: 15,
            device_thresholds: BTreeMap::new(),
        }
    }
}

struct PluginConfigPatch {
    interval_ms: Option<u64>,
    keep_asleep_sec: Option<u64>,
    history_enabled: Option<bool>,
    vibrate_on_low_battery: Option<bool>,
    global_threshold: Option<i32>,
    device_thresholds: Option<BTreeMap<String, i32>>,
}

struct TrackedDevice {
    status: DeviceStatus,
    seen: Instant,
}

struct ParentHandle(HANDLE);

impl ParentHandle {
    fn open(pid: u32) -> Option<Self> {
        let handle = unsafe {
            OpenProcess(PROCESS_SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, false, pid).ok()?
        };
        if handle.is_invalid() {
            return None;
        }
        Some(Self(handle))
    }

    fn is_alive(&self) -> bool {
        unsafe {
            if WaitForSingleObject(self.0, 0) == WAIT_OBJECT_0 {
                return false;
            }
            let mut code = 0u32;
            if GetExitCodeProcess(self.0, &mut code).is_ok() {
                return code == STILL_ACTIVE_CODE;
            }
            false
        }
    }
}

impl Drop for ParentHandle {
    fn drop(&mut self) {
        unsafe {
            let _ = CloseHandle(self.0);
        }
    }
}

fn escape_json(s: &str) -> String {
    let mut o = String::with_capacity(s.len() + 8);
    for c in s.chars() {
        match c {
            '"' => o.push_str("\\\""),
            '\\' => o.push_str("\\\\"),
            '\n' => o.push_str("\\n"),
            '\r' => o.push_str("\\r"),
            '\t' => o.push_str("\\t"),
            c if (c as u32) < 0x20 => o.push_str(&format!("\\u{:04x}", c as u32)),
            c => o.push(c),
        }
    }
    o
}

fn unescape_json_str(raw: &str) -> String {
    let mut out = String::with_capacity(raw.len());
    let mut chars = raw.chars();
    while let Some(c) = chars.next() {
        if c != '\\' {
            out.push(c);
            continue;
        }
        match chars.next() {
            Some('"') => out.push('"'),
            Some('\\') => out.push('\\'),
            Some('/') => out.push('/'),
            Some('n') => out.push('\n'),
            Some('r') => out.push('\r'),
            Some('t') => out.push('\t'),
            Some('u') => {
                let hex: String = chars.by_ref().take(4).collect();
                if let Ok(code) = u32::from_str_radix(&hex, 16)
                    && let Some(ch) = char::from_u32(code)
                {
                    out.push(ch);
                }
            }
            Some(other) => out.push(other),
            None => break,
        }
    }
    out
}

fn find_json_field_raw<'a>(json: &'a str, key: &str) -> Option<&'a str> {
    let needle = format!("\"{}\"", key);
    let bytes = json.as_bytes();
    let mut search_from = 0usize;
    while let Some(rel) = json[search_from..].find(&needle) {
        let key_start = search_from + rel;
        let after_key = key_start + needle.len();
        let rest = json[after_key..].trim_start();
        if let Some(after_colon) = rest.strip_prefix(':') {
            let val = after_colon.trim_start();
            if val.starts_with('"') {
                let mut i = 1usize;
                let vb = val.as_bytes();
                while i < vb.len() {
                    if vb[i] == b'\\' {
                        i += 2;
                        continue;
                    }
                    if vb[i] == b'"' {
                        return Some(&val[..=i]);
                    }
                    i += 1;
                }
                return None;
            } else if val.starts_with('{') {
                let mut depth = 0i32;
                let mut in_str = false;
                let mut esc = false;
                for (idx, ch) in val.char_indices() {
                    if in_str {
                        if esc {
                            esc = false;
                        } else if ch == '\\' {
                            esc = true;
                        } else if ch == '"' {
                            in_str = false;
                        }
                        continue;
                    }
                    match ch {
                        '"' => in_str = true,
                        '{' => depth += 1,
                        '}' => {
                            depth -= 1;
                            if depth == 0 {
                                return Some(&val[..=idx]);
                            }
                        }
                        _ => {}
                    }
                }
                return None;
            } else {
                let end = val
                    .find(|c: char| c == ',' || c == '}' || c.is_whitespace())
                    .unwrap_or(val.len());
                return Some(&val[..end]);
            }
        }
        if after_key >= bytes.len() {
            break;
        }
        search_from = after_key;
    }
    None
}

fn json_str(json: &str, key: &str) -> Option<String> {
    let raw = find_json_field_raw(json, key)?;
    if raw == "null" {
        return None;
    }
    raw.strip_prefix('"')
        .and_then(|s| s.strip_suffix('"'))
        .map(unescape_json_str)
}

fn json_bool(json: &str, key: &str) -> Option<bool> {
    match find_json_field_raw(json, key)? {
        "true" => Some(true),
        "false" => Some(false),
        _ => None,
    }
}

fn json_u64(json: &str, key: &str) -> Option<u64> {
    find_json_field_raw(json, key)?.parse::<u64>().ok()
}

fn json_i32(json: &str, key: &str) -> Option<i32> {
    find_json_field_raw(json, key)?.parse::<i32>().ok()
}

fn parse_thresholds_object(raw: &str) -> BTreeMap<String, i32> {
    let mut map = BTreeMap::new();
    let trimmed = raw.trim();
    let Some(inner) = trimmed.strip_prefix('{').and_then(|s| s.strip_suffix('}')) else {
        return map;
    };
    let bytes = inner.as_bytes();
    let mut i = 0usize;
    while i < bytes.len() {
        while i < bytes.len() && (bytes[i].is_ascii_whitespace() || bytes[i] == b',') {
            i += 1;
        }
        if i >= bytes.len() || bytes[i] != b'"' {
            break;
        }
        i += 1;
        let key_start = i;
        while i < bytes.len() {
            if bytes[i] == b'\\' {
                i += 2;
                continue;
            }
            if bytes[i] == b'"' {
                break;
            }
            i += 1;
        }
        if i >= bytes.len() {
            break;
        }
        let key = unescape_json_str(&inner[key_start..i]);
        i += 1;
        while i < bytes.len() && bytes[i] != b':' {
            i += 1;
        }
        if i >= bytes.len() {
            break;
        }
        i += 1;
        while i < bytes.len() && bytes[i].is_ascii_whitespace() {
            i += 1;
        }
        let val_start = i;
        while i < bytes.len() && !matches!(bytes[i], b',' | b'}') && !bytes[i].is_ascii_whitespace() {
            i += 1;
        }
        if let Ok(v) = inner[val_start..i].parse::<i32>() {
            map.insert(key, v.clamp(1, 99));
        }
    }
    map
}

fn parse_stdin_command(line: &str) -> Option<Command> {
    let trimmed = line.trim();
    if trimmed.is_empty() {
        return None;
    }
    if !trimmed.starts_with('{') {
        let lower = trimmed.to_ascii_lowercase();
        return match lower.as_str() {
            "exit" | "quit" => Some(Command::Exit),
            "poll" | "refresh" => Some(Command::Poll { rescan: false }),
            "rescan" => Some(Command::Poll { rescan: true }),
            _ => None,
        };
    }
    let cmd = json_str(trimmed, "cmd")?.to_ascii_lowercase();
    match cmd.as_str() {
        "exit" | "quit" => Some(Command::Exit),
        "poll" | "refresh" => Some(Command::Poll { rescan: false }),
        "rescan" => Some(Command::Poll { rescan: true }),
        "set_cooler_gear" => {
            let key = json_str(trimmed, "key").filter(|key| key.starts_with("bt:") && key.len() > 3)?;
            let gear = json_u64(trimmed, "gear").filter(|g| (1..=4).contains(g))? as u8;
            let request = json_u64(trimmed, "requestId").filter(|id| *id > 0)?;
            let expected_rpm = json_u64(trimmed, "expectedRpm").filter(|rpm| (1300..=4000).contains(rpm))? as u16;
            let expires_ms = json_u64(trimmed, "expiresMs")?;
            Some(Command::SelectGear { key, selection: bs2pro::Selection { gear, expected_rpm, temperature: None, preferred_gear: None, request, expires_ms } })
        }
        "enable_cooler_smart" | "cooler_temperature" | "disable_cooler_smart" => {
            let key = json_str(trimmed, "key").filter(|key| key.starts_with("bt:") && key.len() > 3)?;
            let expires_ms = json_u64(trimmed, "expiresMs")?;
            if cmd == "disable_cooler_smart" {
                let request = json_u64(trimmed, "requestId").filter(|id| *id > 0)?;
                let preferred_gear = json_u64(trimmed, "gear").filter(|g| (1..=4).contains(g))? as u8;
                Some(Command::SelectGear { key, selection: bs2pro::Selection {
                    gear: 0, expected_rpm: 0, temperature: None, preferred_gear: Some(preferred_gear), request, expires_ms,
                } })
            } else if cmd == "cooler_temperature" {
                let celsius = json_u64(trimmed, "temperature").filter(|t| (0..=125).contains(t))? as i16;
                Some(Command::CoolerTemperature { key, sample: bs2pro::Temperature { celsius, expires_ms } })
            } else {
                let request = json_u64(trimmed, "requestId").filter(|id| *id > 0)?;
                Some(Command::SelectGear { key, selection: bs2pro::Selection {
                    gear: 0, expected_rpm: 0, temperature: Some(json_u64(trimmed, "temperature").filter(|t| (0..=125).contains(t))? as i16), preferred_gear: None, request, expires_ms,
                } })
            }
        }
        "set_dpi" => {
            let key = json_str(trimmed, "key")?;
            let slot = json_u64(trimmed, "slot").unwrap_or(0) as usize;
            let value = json_u64(trimmed, "value").unwrap_or(0).min(u16::MAX as u64) as u16;
            let mode = json_str(trimmed, "mode").unwrap_or_default();
            let edit = mode.eq_ignore_ascii_case("edit")
                || json_bool(trimmed, "edit").unwrap_or(false);
            Some(Command::SetDpi {
                key,
                slot,
                value,
                edit,
            })
        }
        "clear_history" => Some(Command::ClearHistory {
            key: json_str(trimmed, "key").filter(|s| !s.is_empty()),
        }),
        "forget_device" => Some(Command::ForgetDevice {
            key: json_str(trimmed, "key")?, request_id: json_u64(trimmed, "requestId"),
        }),
        "config" => Some(Command::UpdateConfig(PluginConfigPatch {
            interval_ms: json_u64(trimmed, "intervalMs").map(|v| v.clamp(2_000, 300_000)),
            keep_asleep_sec: json_u64(trimmed, "keepAsleepSec"),
            history_enabled: json_bool(trimmed, "historyEnabled"),
            vibrate_on_low_battery: json_bool(trimmed, "vibrateOnLowBattery"),
            global_threshold: json_i32(trimmed, "globalThreshold").map(|v| v.clamp(1, 99)),
            device_thresholds: find_json_field_raw(trimmed, "deviceThresholds")
                .map(parse_thresholds_object),
        })),
        _ => None,
    }
}

fn kind_slug(k: DeviceKind) -> &'static str {
    match k {
        DeviceKind::Mouse => "mouse",
        DeviceKind::Headset => "headset",
        DeviceKind::Earbuds => "earbuds",
        DeviceKind::Keyboard => "keyboard",
        DeviceKind::Gamepad => "gamepad",
        DeviceKind::Phone => "phone",
        DeviceKind::Microphone => "microphone",
        DeviceKind::Speaker => "speaker",
        _ => "other",
    }
}

fn now_unix_secs() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0)
}

fn opt_f64_json(v: Option<f64>) -> String {
    match v {
        Some(x) if x.is_finite() => format!("{x:.3}"),
        _ => "null".to_string(),
    }
}

fn history_window_points(pts: &[Point], now: u64) -> Vec<Point> {
    let cutoff = now.saturating_sub(HISTORY_WINDOW_SECS);
    let first = pts.iter().position(|p| p.t >= cutoff).unwrap_or(pts.len());
    let keep_from = if first < pts.len() && first > 0 && !pts[first].starts() {
        first - 1
    } else {
        first
    };
    pts[keep_from..].to_vec()
}

fn is_bs2_pro(s: &DeviceStatus) -> bool {
    s.key.starts_with("bt:") && (s.hw == Some(bs2pro::ID) ||
        s.name.split_ascii_whitespace().collect::<String>().eq_ignore_ascii_case("flydigibs2pro"))
}

fn device_to_json(s: &DeviceStatus, history: &History, history_enabled: bool, now: u64) -> String {
    if is_bs2_pro(s) {
        return format!(
            r#"{{"key":"{}","name":"{}","via":"{}","kind":"cooler","percent":null,"charging":false,"full":false,"asleep":false,"connected":{}}}"#,
            escape_json(&s.key), escape_json(&s.name), escape_json(&s.via), s.connected && !s.asleep
        );
    }
    let detail = if s.detail.is_empty() {
        s.buds.and_then(|b| b.levels()).unwrap_or_default()
    } else {
        s.detail.clone()
    };
    let measured_at = s
        .measured_at
        .map(|v| v.to_string())
        .unwrap_or_else(|| "null".to_string());
    let buds_json = match s.buds {
        Some(b) => {
            let (case_pct, case_chg) = match b.case {
                Some((p, c)) => (p.to_string(), if c { "true" } else { "false" }),
                None => ("null".to_string(), "false"),
            };
            format!(
                "{{\"left\":{},\"right\":{},\"leftCharging\":{},\"rightCharging\":{},\"casePercent\":{},\"caseCharging\":{}}}",
                b.left, b.right, b.left_charging, b.right_charging, case_pct, case_chg
            )
        }
        None => "null".to_string(),
    };
    let (hw_vid, hw_pid) = match s.hw {
        Some((vid, pid)) => (vid.to_string(), pid.to_string()),
        None => ("null".to_string(), "null".to_string()),
    };
    let dpi_json = match s.dpi {
        Some(ref dpi) if !dpi.stages.is_empty() => {
            let stages: Vec<String> = dpi.stages.iter().map(|(_, v)| v.to_string()).collect();
            let editable = dpi.stages.iter().any(|(token, _)| *token != 0)
                && !s.key.starts_with("logi:");
            format!(
                "{{\"active\":{},\"stages\":[{}],\"editable\":{}}}",
                dpi.active,
                stages.join(","),
                editable
            )
        }
        _ => "null".to_string(),
    };
    let charging = s.charging || s.is_charging_estimated();
    let pts = if history_enabled {
        history.series(&s.key)
    } else {
        Vec::new()
    };
    let current = (s.connected && !s.asleep && s.percent >= 0).then_some((s.percent, charging));
    let st = stats::compute(&pts, current);
    let (remaining_h, to_full_h, early_est) = if s.connected && !s.asleep && s.percent >= 0 {
        if charging {
            let est = st.time_left(s.percent, true);
            (
                None,
                est.map(|(h, _)| h).or(st.to_full_h),
                est.is_some_and(|(_, e)| e.early),
            )
        } else {
            let est = st.time_left(s.percent, false);
            (
                est.map(|(h, _)| h).or(st.remaining_h),
                None,
                est.is_some_and(|(_, e)| e.early),
            )
        }
    } else {
        (None, None, false)
    };
    let discharge_rate = st.discharge_estimate().map(|e| e.rate).or(st.discharge_rate);
    let charge_rate = st.charge_estimate().map(|e| e.rate).or(st.charge_rate);
    let stats_json = format!(
        "{{\"remainingHours\":{},\"toFullHours\":{},\"dischargeRatePerHour\":{},\"chargeRatePerHour\":{},\"earlyEstimate\":{},\"readings\":{},\"monitoredSecs\":{}}}",
        opt_f64_json(remaining_h),
        opt_f64_json(to_full_h),
        opt_f64_json(discharge_rate),
        opt_f64_json(charge_rate),
        early_est,
        st.readings,
        st.monitored_secs
    );
    let window_pts = history_window_points(&pts, now);
    let history_items: Vec<String> = window_pts
        .iter()
        .map(|p| {
            format!(
                "{{\"t\":{},\"level\":{},\"charging\":{},\"start\":{}}}",
                p.t,
                p.level,
                p.charging(),
                p.starts()
            )
        })
        .collect();
    format!(
        "{{\"key\":\"{}\",\"name\":\"{}\",\"via\":\"{}\",\"kind\":\"{}\",\"percent\":{},\"level\":\"{}\",\"detail\":\"{}\",\"charging\":{},\"full\":{},\"asleep\":{},\"connected\":{},\"measuredAt\":{},\"buds\":{},\"hwVid\":{},\"hwPid\":{},\"supportsVibration\":{},\"dpi\":{},\"stats\":{},\"history12h\":[{}]}}",
        escape_json(&s.key),
        escape_json(&s.name),
        escape_json(&s.via),
        kind_slug(s.kind),
        if (0..=100).contains(&s.percent) { s.percent.to_string() } else { "null".into() },
        escape_json(&s.level_text),
        escape_json(&detail),
        s.charging || s.is_charging_estimated(),
        s.shows_full(),
        s.asleep,
        s.connected,
        measured_at,
        buds_json,
        hw_vid,
        hw_pid,
        s.vibration_product().is_some(),
        dpi_json,
        stats_json,
        history_items.join(",")
    )
}

fn snapshot_to_json(
    devices: &[&DeviceStatus],
    history: &History,
    history_enabled: bool,
    now: u64,
) -> String {
    let items: Vec<String> = devices
        .iter()
        .map(|s| device_to_json(s, history, history_enabled, now))
        .collect();
    format!(
        "{{\"schemaVersion\":1,\"pluginId\":\"{}\",\"timestamp\":{},\"devices\":[{}]}}\n",
        PLUGIN_ID,
        now,
        items.join(",")
    )
}

// Only restore the paired unit reported by this scan, never all devices in history.
// A cached level keeps its measurement time and must not trigger DPI writes or alerts.
fn sleeping_reading(mut status: DeviceStatus, history: &History, keep_secs: u64, now: u64) -> Option<TrackedDevice> {
    let known_unit = status.key.starts_with("logi:unit:") || status.key.starts_with("lofree:");
    if status.connected || status.hw.is_none() || !known_unit {
        return None;
    }
    let point = history.latest(&status.key)?;
    let age = now.checked_sub(point.t)?;
    if age >= keep_secs {
        return None;
    }
    status.percent = i32::from(point.level);
    status.measured_at = Some(point.t);
    status.asleep = true;
    status.connected = true;
    status.charging = false;
    status.charging_estimated = false;
    status.full = false;
    status.dpi = None;
    Some(TrackedDevice {
        status,
        seen: Instant::now().checked_sub(Duration::from_secs(age))?,
    })
}

// 接收器占位只描述当前接口，换回空间站读数后不能再保留一张休眠卡。
// 反向切换只淘汰该次快照中缺席的飞智来源，不迁移 UID、读数或历史。
fn replaced_receiver_source(previous: &DeviceStatus, current: &DeviceStatus) -> bool {
    if previous.kind != DeviceKind::Gamepad || current.kind != DeviceKind::Gamepad
        || previous.hw != Some((0x045e, 0x028e)) || current.hw != previous.hw
    {
        return false;
    }
    let native = |s: &DeviceStatus| s.key.starts_with("flydigi:station:") || s.key == "flydigi:028e";
    let receiver = |s: &DeviceStatus| s.key.starts_with("flydigi:receiver:")
        && s.receiver.as_ref().is_none_or(|r| r.only_receiver);
    (receiver(previous) && native(current)) || (native(previous) && receiver(current))
}

fn update_tracked(
    tracked: &mut BTreeMap<String, TrackedDevice>,
    polled: Vec<DeviceStatus>,
    config: &PluginConfig,
    history: &History,
) {
    let keep_asleep_sec = config.keep_asleep_sec;
    let now = Instant::now();
    let mut seen_keys = BTreeSet::new();

    for mut s in polled {
        if s.is_system() || s.key.starts_with("demo:") || s.key.is_empty() {
            continue;
        }
        if is_bs2_pro(&s) {
            // Windows reports a battery service even for this externally powered cooler.
            s.percent = -1;
            s.charging = false;
            s.charging_estimated = false;
            s.full = false;
            s.level_text.clear();
            s.measured_at = None;
        }
        if !s.connected {
            if !seen_keys.insert(s.key.clone()) {
                continue;
            }
            if let Some(entry) = tracked.get_mut(&s.key) {
                let hw_present = entry.status.hw.is_none_or(|_| hid_device_present(&entry.status));
                if entry.status.percent >= 0
                    && hw_present
                    && keep_asleep_sec > 0
                    && entry.seen.elapsed().as_secs() < keep_asleep_sec
                {
                    entry.status.asleep = true;
                    entry.status.connected = true;
                    entry.status.charging = false;
                    entry.status.charging_estimated = false;
                    entry.status.full = false;
                } else {
                    tracked.remove(&s.key);
                }
            } else if config.history_enabled
                && let Some(entry) = sleeping_reading(s.clone(), history, keep_asleep_sec, now_unix_secs())
            {
                tracked.insert(entry.status.key.clone(), entry);
            }
            // An explicit link-down response identifies the keyboard even before its first
            // reading. Never turn a missing measurement into 0% or a new history point.
            if keep_asleep_sec > 0 && s.asleep && s.key.starts_with("lofree:") {
                tracked.entry(s.key.clone()).or_insert(TrackedDevice { status: s, seen: now });
            }
            continue;
        }

        seen_keys.insert(s.key.clone());

        if s.percent < 0 && s.level_text.is_empty() {
            if let Some(prev) = tracked.get(&s.key) {
                if keep_asleep_sec > 0
                    && prev.seen.elapsed().as_secs() < keep_asleep_sec
                    && prev.status.percent >= 0
                    && hid_device_present(&prev.status)
                {
                    let mut cached = prev.status.clone();
                    cached.asleep = true;
                    cached.connected = true;
                    cached.charging = false;
                    cached.charging_estimated = false;
                    cached.full = false;
                    tracked.insert(
                        s.key.clone(),
                        TrackedDevice {
                            status: cached,
                            seen: prev.seen,
                        },
                    );
                    continue;
                }
            }
        }

        if s.measured_at.is_none() && s.connected && !s.asleep && s.percent >= 0 {
            s.measured_at = Some(now_unix_secs());
        }
        tracked.insert(s.key.clone(), TrackedDevice { status: s, seen: now });
    }

    let missing_keys: Vec<String> = tracked
        .keys()
        .filter(|k| !seen_keys.contains(*k))
        .cloned()
        .collect();

    for key in missing_keys {
        if let Some(old) = tracked.get(&key)
            && (key.starts_with("flydigi:receiver:") || key.starts_with("flydigi:station:") || key == "flydigi:028e")
            && seen_keys.iter().filter_map(|id| tracked.get(id))
                .any(|new| replaced_receiver_source(&old.status, &new.status))
        {
            tracked.remove(&key);
            continue;
        }
        let Some(entry) = tracked.get_mut(&key) else {
            continue;
        };
        let hw_present = hid_device_present(&entry.status);
        let age_sec = entry.seen.elapsed().as_secs();
        if age_sec >= keep_asleep_sec {
            tracked.remove(&key);
            continue;
        }
        let missing = missing_device(
            entry.status.hw,
            hw_present,
            entry.status.grace_sec,
            age_sec,
            MIN_GRACE_SEC,
        );
        let retain_receiver_sleep =
            keep_asleep_sec > 0 && entry.status.hw.is_some() && hw_present && age_sec < keep_asleep_sec;
        match missing {
            Missing::Asleep | Missing::Keep => {
                entry.status.asleep = true;
                entry.status.connected = true;
                entry.status.charging = false;
                entry.status.charging_estimated = false;
                entry.status.full = false;
            }
            Missing::Remove if retain_receiver_sleep => {
                entry.status.asleep = true;
                entry.status.connected = true;
                entry.status.charging = false;
                entry.status.charging_estimated = false;
                entry.status.full = false;
            }
            Missing::Remove => {
                tracked.remove(&key);
            }
        }
    }
}

fn record_history(
    tracked: &BTreeMap<String, TrackedDevice>,
    history: &mut History,
    config: &PluginConfig,
    now: u64,
) {
    if !config.history_enabled {
        return;
    }
    let mins = ((config.interval_ms / 60_000).max(1)) as u32;
    let gap = gap_limit(mins);
    for entry in tracked.values() {
        let s = &entry.status;
        if !s.connected || s.asleep || !(0..=100).contains(&s.percent) {
            continue;
        }
        history.record(
            &s.key,
            now,
            s.percent,
            s.charging || s.is_charging_estimated(),
            s.shows_full(),
            gap,
        );
    }
    history.prune(now);
}

fn check_vibrations(
    tracked: &BTreeMap<String, TrackedDevice>,
    vibrations: &mut Vibrations,
    config: &PluginConfig,
) {
    let now = Instant::now();
    vibrations.retain_live(|key| tracked.get(key).and_then(|e| e.status.vibration_product()));
    for entry in tracked.values() {
        let s = &entry.status;
        let Some(product) = s.vibration_product() else {
            continue;
        };
        let threshold = config
            .device_thresholds
            .get(&s.key)
            .copied()
            .unwrap_or(config.global_threshold)
            .clamp(0, 99) as u32;
        let prefs = Preferences {
            notify: false,
            notify_threshold: threshold,
            vibration: Some(Vibration {
                product,
                enabled: config.vibrate_on_low_battery,
                pattern: Pattern {
                    threshold,
                    pulses: 2,
                    intensity: 75,
                    duration_ms: 220,
                    pause_ms: 140,
                    repeat_minutes: 0,
                },
            }),
        };
        vibrations.read(s, prefs, now);
    }
}

fn load_history(path: &Path) -> History {
    match std::fs::read(path) {
        Ok(bytes) => History::decode(&bytes),
        Err(_) => History::default(),
    }
}

fn save_history_if_dirty(history: &mut History, path: &Path) {
    if !history.is_dirty() {
        return;
    }
    if let Some(parent) = path.parent() {
        let _ = std::fs::create_dir_all(parent);
    }
    let _ = history.save_to(path);
}

fn emit_snapshot(
    tracked: &BTreeMap<String, TrackedDevice>,
    history: &History,
    config: &PluginConfig,
) {
    let now = now_unix_secs();
    let mut list: Vec<&DeviceStatus> = tracked.values().map(|t| &t.status).collect();
    list.sort_by(|a, b| a.name.to_lowercase().cmp(&b.name.to_lowercase()).then(a.key.cmp(&b.key)));
    let line = snapshot_to_json(&list, history, config.history_enabled, now);
    let mut out = std::io::stdout().lock();
    let _ = out.write_all(line.as_bytes());
    let _ = out.flush();
}

struct CliArgs {
    once: bool,
    parent_pid: Option<u32>,
    data_dir: Option<PathBuf>,
    config: PluginConfig,
}

fn parse_args() -> CliArgs {
    let args: Vec<String> = std::env::args().collect();
    let mut once = false;
    let mut parent_pid = None;
    let mut data_dir = None;
    let mut config = PluginConfig::default();
    let mut i = 1usize;
    while i < args.len() {
        let arg = args[i].as_str();
        if arg == "--once" {
            once = true;
        } else if arg == "--parent-pid" && i + 1 < args.len() {
            parent_pid = args[i + 1].parse::<u32>().ok().filter(|&p| p > 0);
            i += 1;
        } else if let Some(rest) = arg.strip_prefix("--parent-pid=") {
            parent_pid = rest.parse::<u32>().ok().filter(|&p| p > 0);
        } else if arg == "--interval-ms" && i + 1 < args.len() {
            if let Ok(v) = args[i + 1].parse::<u64>() {
                config.interval_ms = v.clamp(2_000, 300_000);
            }
            i += 1;
        } else if let Some(rest) = arg.strip_prefix("--interval-ms=") {
            if let Ok(v) = rest.parse::<u64>() {
                config.interval_ms = v.clamp(2_000, 300_000);
            }
        } else if arg == "--data-dir" && i + 1 < args.len() {
            data_dir = Some(PathBuf::from(&args[i + 1]));
            i += 1;
        } else if let Some(rest) = arg.strip_prefix("--data-dir=") {
            data_dir = Some(PathBuf::from(rest));
        } else if arg == "--keep-asleep-sec" && i + 1 < args.len() {
            if let Ok(v) = args[i + 1].parse::<u64>() {
                config.keep_asleep_sec = v;
            }
            i += 1;
        } else if let Some(rest) = arg.strip_prefix("--keep-asleep-sec=") {
            if let Ok(v) = rest.parse::<u64>() {
                config.keep_asleep_sec = v;
            }
        } else if arg == "--history-enabled" && i + 1 < args.len() {
            config.history_enabled = !args[i + 1].eq_ignore_ascii_case("false");
            i += 1;
        } else if let Some(rest) = arg.strip_prefix("--history-enabled=") {
            config.history_enabled = !rest.eq_ignore_ascii_case("false");
        } else if arg == "--vibrate" && i + 1 < args.len() {
            config.vibrate_on_low_battery = args[i + 1].eq_ignore_ascii_case("true");
            i += 1;
        } else if let Some(rest) = arg.strip_prefix("--vibrate=") {
            config.vibrate_on_low_battery = rest.eq_ignore_ascii_case("true");
        } else if arg == "--low-threshold" && i + 1 < args.len() {
            if let Ok(v) = args[i + 1].parse::<i32>() {
                config.global_threshold = v.clamp(1, 99);
            }
            i += 1;
        } else if let Some(rest) = arg.strip_prefix("--low-threshold=") {
            if let Ok(v) = rest.parse::<i32>() {
                config.global_threshold = v.clamp(1, 99);
            }
        }
        i += 1;
    }
    CliArgs {
        once,
        parent_pid,
        data_dir,
        config,
    }
}

fn resolve_history_path(data_dir: Option<&Path>) -> PathBuf {
    if let Some(dir) = data_dir {
        return dir.join("history.bin");
    }
    std::env::current_exe()
        .ok()
        .and_then(|p| p.parent().map(|d| d.join("history.bin")))
        .unwrap_or_else(|| PathBuf::from("history.bin"))
}

fn handle_set_dpi(
    tracked: &mut BTreeMap<String, TrackedDevice>,
    key: &str,
    slot: usize,
    value: u16,
    edit: bool,
) -> bool {
    let Some(entry) = tracked.get_mut(key) else {
        return false;
    };
    if !entry.status.connected || entry.status.asleep {
        return false;
    }
    let next = if key.starts_with("logi:") {
        logitech::set_dpi(key, value)
    } else if let Some((vid, pid)) = entry.status.hw {
        if vid == 0x1532 {
            if edit {
                razer::set_dpi_value(vid, pid, slot, value)
            } else {
                razer::set_dpi_stage(vid, pid, slot)
            }
        } else {
            None
        }
    } else {
        None
    };
    if let Some(dpi) = next {
        entry.status.dpi = Some(dpi);
        return true;
    }
    false
}

fn poll_and_emit(
    monitors: &mut BTreeMap<String, bs2pro::Monitor>,
    tracked: &mut BTreeMap<String, TrackedDevice>,
    history: &mut History,
    history_path: &Path,
    vibrations: &mut Vibrations,
    config: &PluginConfig,
    rescan: bool,
) {
    let mut polled = poll_devices(rescan);
    let interfaces: BTreeMap<_, _> = bs2pro::interfaces().collect();
    for device in &mut polled {
        if interfaces.contains_key(&device.key) {
            device.hw = Some(bs2pro::ID);
        }
    }
    update_tracked(tracked, polled, config, history);
    monitors.retain(|key, monitor| interfaces.get(key).is_some_and(|c| c.path == monitor.path)
        && tracked.get(key).is_some_and(|t| t.status.connected && !t.status.asleep));
    record_history(tracked, history, config, now_unix_secs());
    save_history_if_dirty(history, history_path);
    check_vibrations(tracked, vibrations, config);
    emit_snapshot(tracked, history, config);
    for (key, interface) in interfaces {
        if !monitors.contains_key(&key)
            && tracked.get(&key).is_some_and(|t| t.status.connected && !t.status.asleep)
            && let Some(monitor) = bs2pro::Monitor::start(key.clone(), interface)
        {
            monitors.insert(key, monitor);
        }
    }
}

fn main() {
    batteryhub::i18n::set_language("en");
    let cli = parse_args();
    let mut config = cli.config;
    let history_path = resolve_history_path(cli.data_dir.as_deref());
    // Even when history recording is disabled, load the existing store so a permanent
    // device removal can erase it instead of letting a later enablement restore stale data.
    let mut history = load_history(&history_path);
    let mut tracked = BTreeMap::new();
    let mut vibrations = Vibrations::default();
    let mut monitors = BTreeMap::new();

    if cli.once {
        update_tracked(&mut tracked, poll_devices(true), &config, &history);
        emit_snapshot(&tracked, &history, &config);
        return;
    }

    let parent = cli.parent_pid.and_then(ParentHandle::open);
    if cli.parent_pid.is_some() && parent.is_none() {
        return;
    }

    let (tx, rx) = mpsc::channel::<Command>();
    std::thread::spawn(move || {
        let stdin = std::io::stdin();
        let mut line = String::new();
        let mut lock = stdin.lock();
        loop {
            line.clear();
            match lock.read_line(&mut line) {
                Ok(0) | Err(_) => {
                    let _ = tx.send(Command::Exit);
                    break;
                }
                Ok(_) => {
                    if let Some(cmd) = parse_stdin_command(&line) {
                        let is_exit = matches!(cmd, Command::Exit);
                        let _ = tx.send(cmd);
                        if is_exit {
                            break;
                        }
                    }
                }
            }
        }
    });

    poll_and_emit(
        &mut monitors,
        &mut tracked,
        &mut history,
        &history_path,
        &mut vibrations,
        &config,
        true,
    );
    let mut last_poll = Instant::now();

    loop {
        if let Some(ref p) = parent {
            if !p.is_alive() {
                break;
            }
        }

        let interval = Duration::from_millis(config.interval_ms);
        let until_next = interval.saturating_sub(last_poll.elapsed());
        let wait = until_next.min(Duration::from_millis(500));
        match rx.recv_timeout(wait) {
            Ok(Command::Exit) => break,
            Ok(Command::Poll { rescan }) => {
                poll_and_emit(
                    &mut monitors,
                    &mut tracked,
                    &mut history,
                    &history_path,
                    &mut vibrations,
                    &config,
                    rescan,
                );
                last_poll = Instant::now();
            }
            Ok(Command::SelectGear { key, selection }) => {
                if let Some(monitor) = monitors.get(&key) {
                    if let Err(err) = monitor.commands.try_send(selection) {
                        match err {
                            mpsc::TrySendError::Full(req) | mpsc::TrySendError::Disconnected(req) => req.result(&key, false),
                        }
                    }
                } else {
                    selection.result(&key, false);
                }
            }
            Ok(Command::CoolerTemperature { key, sample }) => {
                if let Some(monitor) = monitors.get(&key) {
                    *monitor.temperature.lock().unwrap() = Some(sample);
                }
            }
            Ok(Command::SetDpi {
                key,
                slot,
                value,
                edit,
            }) => {
                if handle_set_dpi(&mut tracked, &key, slot, value, edit) {
                    emit_snapshot(&tracked, &history, &config);
                }
            }
            Ok(Command::ClearHistory { key }) => {
                let mut changed = false;
                match key {
                    Some(k) => changed = history.remove(&k),
                    None => {
                        let keys: Vec<String> = history.keys().cloned().collect();
                        for k in keys {
                            changed |= history.remove(&k);
                        }
                    }
                }
                if changed {
                    history.flush();
                    let _ = history.save_to(&history_path);
                }
                emit_snapshot(&tracked, &history, &config);
            }
            Ok(Command::ForgetDevice { key, request_id }) => {
                let keys = tracked.keys().filter(|candidate| {
                    candidate.eq_ignore_ascii_case(&key)
                        || candidate.get(..key.len()).is_some_and(|prefix| prefix.eq_ignore_ascii_case(&key))
                            && candidate.get(key.len()..).is_some_and(|suffix| suffix.starts_with('#'))
                        || candidate.strip_suffix("#before").is_some_and(|base| {
                            base.eq_ignore_ascii_case(&key)
                                || base.get(..key.len()).is_some_and(|prefix| prefix.eq_ignore_ascii_case(&key))
                                    && base.get(key.len()..).is_some_and(|suffix| suffix.starts_with('#'))
                        })
                }).cloned().collect::<Vec<_>>();
                for device_key in &keys {
                    if let Some(device) = tracked.remove(device_key) {
                        monitors.remove(&device.status.key);
                    }
                }
                monitors.remove(&key);
                let removed_hist = history.remove(&key);
                history.flush();
                let saved = history.save_to(&history_path).is_ok();
                let success = saved && !history.keys().any(|candidate| {
                    candidate.eq_ignore_ascii_case(&key)
                        || candidate.get(..key.len()).is_some_and(|prefix| prefix.eq_ignore_ascii_case(&key))
                            && candidate.get(key.len()..).is_some_and(|suffix| suffix.starts_with('#'))
                        || candidate.strip_suffix("#before").is_some_and(|base| {
                            base.eq_ignore_ascii_case(&key)
                                || base.get(..key.len()).is_some_and(|prefix| prefix.eq_ignore_ascii_case(&key))
                                    && base.get(key.len()..).is_some_and(|suffix| suffix.starts_with('#'))
                        })
                });
                if let Some(request_id) = request_id {
                    let mut out = std::io::stdout().lock();
                    let _ = writeln!(out, r#"{{"schemaVersion":1,"pluginId":"{}","timestamp":{},"requestId":{},"deviceForget":{}}}"#, PLUGIN_ID, now_unix_secs(), request_id, success);
                    let _ = out.flush();
                } else if removed_hist && !saved {
                    eprintln!("cannot persist removed history for device {key}");
                }
                if success && (!keys.is_empty() || removed_hist) {
                    emit_snapshot(&tracked, &history, &config);
                }
            }
            Ok(Command::UpdateConfig(patch)) => {
                let mut need_emit = false;
                if let Some(ms) = patch.interval_ms {
                    config.interval_ms = ms;
                }
                if let Some(sec) = patch.keep_asleep_sec {
                    config.keep_asleep_sec = sec;
                    if sec == 0 {
                        let before = tracked.len();
                        tracked.retain(|_, e| !e.status.asleep);
                        need_emit |= tracked.len() != before;
                    }
                }
                if let Some(enabled) = patch.history_enabled {
                    if config.history_enabled != enabled {
                        config.history_enabled = enabled;
                        if enabled && history.keys().next().is_none() {
                            history = load_history(&history_path);
                        }
                        need_emit = true;
                    }
                }
                if let Some(vib) = patch.vibrate_on_low_battery {
                    config.vibrate_on_low_battery = vib;
                    if !vib {
                        vibrations.cancel_active();
                    }
                }
                if let Some(th) = patch.global_threshold {
                    config.global_threshold = th;
                }
                if let Some(map) = patch.device_thresholds {
                    config.device_thresholds = map;
                }
                check_vibrations(&tracked, &mut vibrations, &config);
                if need_emit {
                    emit_snapshot(&tracked, &history, &config);
                }
            }
            Err(mpsc::RecvTimeoutError::Disconnected) => break,
            Err(mpsc::RecvTimeoutError::Timeout) => {
                if last_poll.elapsed() >= interval {
                    poll_and_emit(
                        &mut monitors,
                        &mut tracked,
                        &mut history,
                        &history_path,
                        &mut vibrations,
                        &config,
                        false,
                    );
                    last_poll = Instant::now();
                }
            }
        }
    }

    for monitor in monitors.values() { monitor.request_stop(); }
    drop(monitors);
    vibrations.shutdown();
    if config.history_enabled {
        history.flush();
        save_history_if_dirty(&mut history, &history_path);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn bs2_pro_never_contributes_bluetooth_battery_or_history() {
        let mut tracked = BTreeMap::new();
        let cfg = PluginConfig::default();
        let mut history = History::default();
        let now = now_unix_secs();
        let cooler = DeviceStatus {
            key: "bt:{one}".into(), name: "FlyDigi BS2PRO".into(), via: "Bluetooth".into(),
            percent: 94, connected: true, charging: true, ..Default::default()
        };
        let other = DeviceStatus { key: "bt:{two}".into(), name: "FlyDigi Apex 5".into(), ..cooler.clone() };
        update_tracked(&mut tracked, vec![cooler, other], &cfg, &history);
        record_history(&tracked, &mut history, &cfg, now);
        assert!(history.latest("bt:{one}").is_none());
        assert_eq!(history.latest("bt:{two}").unwrap().level, 94);
        let item = device_to_json(&tracked["bt:{one}"].status, &history, true, now);
        assert_eq!(json_str(&item, "kind").as_deref(), Some("cooler"));
        assert_eq!(find_json_field_raw(&item, "percent"), Some("null"));
        assert_eq!(json_bool(&item, "charging"), Some(false));
        assert!(!item.contains("history12h"));
    }

    #[test]
    fn bs2_smart_control_requires_a_bounded_temperature_and_identity() {
        let smart = r#"{"cmd":"enable_cooler_smart","key":"bt:{a}","temperature":60,"requestId":9,"expiresMs":18446744073709551615}"#;
        assert!(matches!(parse_stdin_command(smart), Some(Command::SelectGear { key, selection: bs2pro::Selection { gear: 0, temperature: Some(60), .. } }) if key == "bt:{a}"));
        for value in ["-1", "126", "null"] {
            assert!(parse_stdin_command(&format!(r#"{{"cmd":"enable_cooler_smart","key":"bt:{{a}}","temperature":{value},"requestId":9,"expiresMs":18446744073709551615}}"#)).is_none());
            assert!(parse_stdin_command(&format!(r#"{{"cmd":"cooler_temperature","key":"bt:{{a}}","temperature":{value},"expiresMs":18446744073709551615}}"#)).is_none());
        }
        assert!(parse_stdin_command(r#"{"cmd":"cooler_temperature","key":"bt:{a}","temperature":60,"expiresMs":18446744073709551615}"#).is_some());
        assert!(matches!(parse_stdin_command(r#"{"cmd":"disable_cooler_smart","key":"bt:{a}","gear":2,"requestId":10,"expiresMs":18446744073709551615}"#), Some(Command::SelectGear { selection: bs2pro::Selection { gear: 0, preferred_gear: Some(2), .. }, .. })));
        assert!(parse_stdin_command(r#"{"cmd":"enable_cooler_smart","key":"bt:{a}","temperature":60,"expiresMs":18446744073709551615}"#).is_none());
    }

    #[test]
    fn bs2_select_command_needs_a_device_and_a_fixed_gear() {
        assert!(parse_stdin_command(r#"{"cmd":"set_cooler_gear","key":"bt:{a}","requestId":7,"expectedRpm":3000,"expiresMs":1000,"gear":3}"#).is_some());
        for value in ["-1", "0", "5", "256", "null"] {
            assert!(parse_stdin_command(&format!(r#"{{"cmd":"set_cooler_gear","key":"bt:{{a}}","requestId":7,"expectedRpm":3000,"expiresMs":1000,"gear":{value}}}"#)).is_none());
        }
        assert!(parse_stdin_command(r#"{"cmd":"set_cooler_gear","requestId":7,"expectedRpm":3000,"expiresMs":1000,"gear":1}"#).is_none());
    }

    fn paired() -> DeviceStatus {
        DeviceStatus {
            key: "logi:unit:one".into(),
            hw: Some((0x046d, 0xc539)),
            connected: false,
            ..Default::default()
        }
    }

    #[test]
    fn lofree_sleep_restores_only_the_last_reading_for_that_receiver() {
        let mut history = History::default();
        let key = "lofree:flow:05ac:024f:container:{one}";
        history.record(key, 1_000, 35, true, false, 60);
        let sleeping = DeviceStatus {
            key: key.into(),
            kind: batteryhub::DeviceKind::Keyboard,
            hw: Some((0x05ac, 0x024f)),
            connected: false,
            ..Default::default()
        };
        let restored = sleeping_reading(sleeping.clone(), &history, 300, 1_030).expect("same sleeping receiver");
        assert_eq!(restored.status.percent, 35);
        assert_eq!(restored.status.measured_at, Some(1_000));
        assert!(restored.status.asleep && !restored.status.charging);
        assert!(sleeping_reading(sleeping.clone(), &history, 300, 1_301).is_none());
        let other = DeviceStatus { key: "lofree:flow:05ac:024f:container:{two}".into(), ..sleeping };
        assert!(sleeping_reading(other, &history, 300, 1_030).is_none());
    }

    #[test]
    fn lofree_sleep_before_first_measurement_is_visible_but_never_zero() {
        let mut history = History::default();
        let mut tracked = BTreeMap::new();
        let config = PluginConfig { history_enabled: true, keep_asleep_sec: 120, ..Default::default() };
        let idle = DeviceStatus {
            key: "lofree:flow:05ac:024f:container:{first}".into(),
            kind: batteryhub::DeviceKind::Keyboard,
            hw: Some((0x05ac, 0x024f)),
            connected: false,
            asleep: true,
            ..Default::default()
        };
        for _ in 0..2 {
            update_tracked(&mut tracked, vec![idle.clone()], &config, &history);
            let item = &tracked[&idle.key].status;
            assert!(item.asleep && !item.connected && item.measured_at.is_none());
            assert!(device_to_json(item, &history, true, 1_000).contains("\"percent\":null"));
            record_history(&tracked, &mut history, &config, 1_000);
            assert!(history.latest(&idle.key).is_none());
        }
        let live = DeviceStatus { connected: true, asleep: false, percent: 35, ..idle.clone() };
        update_tracked(&mut tracked, vec![live], &config, &history);
        assert_eq!(tracked.len(), 1);
        assert_eq!(tracked[&idle.key].status.percent, 35);
        assert!(!tracked[&idle.key].status.asleep);
        update_tracked(&mut tracked, vec![idle], &PluginConfig { keep_asleep_sec: 0, ..config }, &history);
        assert!(tracked.is_empty());
    }

    #[test]
    fn cold_start_only_restores_the_same_recent_sleeping_unit() {
        let mut history = History::default();
        history.record("logi:unit:one", 1_000, 42, true, false, 60);
        let entry = sleeping_reading(paired(), &history, 300, 1_160).unwrap();
        assert!(entry.status.asleep && !entry.status.charging);
        assert_eq!(entry.status.percent, 42);
        assert_eq!(entry.status.measured_at, Some(1_000));
        assert!(entry.seen.elapsed().as_secs() >= 160);
        for (ttl, now) in [(0, 1_000), (300, 1_300), (300, 990)] {
            assert!(sleeping_reading(paired(), &history, ttl, now).is_none());
        }
        let other = DeviceStatus { key: "logi:unit:two".into(), ..paired() };
        assert!(sleeping_reading(other, &history, 300, 1_100).is_none());
    }

    #[test]
    fn waking_replaces_the_old_value_without_a_duplicate_or_fake_reading() {
        let mut history = History::default();
        let now = now_unix_secs();
        history.record("logi:unit:one", now - 60, 32, false, false, 60);
        let mut devices = BTreeMap::new();
        let mut config = PluginConfig::default();
        config.history_enabled = false;
        update_tracked(&mut devices, vec![paired()], &config, &history);
        assert!(devices.is_empty());
        config.history_enabled = true;
        update_tracked(&mut devices, vec![paired()], &config, &history);
        record_history(&devices, &mut history, &config, now);
        assert_eq!(history.latest("logi:unit:one").unwrap().t, now - 60);
        let live = DeviceStatus { connected: true, percent: 25, ..paired() };
        update_tracked(&mut devices, vec![live], &config, &history);
        assert_eq!(devices.len(), 1);
        let current = &devices["logi:unit:one"].status;
        assert_eq!(current.percent, 25);
        assert!(!current.asleep);
    }

    #[test]
    fn only_a_flydigi_source_switch_retires_the_old_card() {
        let pad = DeviceStatus {
            key: "flydigi:receiver:container:one".into(), kind: DeviceKind::Gamepad,
            hw: Some((0x045e, 0x028e)), ..Default::default()
        };
        let station = DeviceStatus { key: "flydigi:station:pad".into(), percent: 60, ..pad.clone() };
        assert!(replaced_receiver_source(&pad, &station));
        assert!(replaced_receiver_source(&station, &pad));
        assert!(!replaced_receiver_source(&pad, &DeviceStatus { key: "xinput:0:0".into(), ..station.clone() }));
        assert!(!replaced_receiver_source(&pad, &DeviceStatus { hw: Some((0x37d7, 0x2502)), ..station.clone() }));
        assert!(!replaced_receiver_source(&pad, &DeviceStatus { key: "flydigi:receiver:container:two".into(), ..pad.clone() }));
    }

    #[test]
    fn explicit_rescan_reenumerates_but_refresh_uses_the_current_interfaces() {
        assert!(matches!(parse_stdin_command("poll"), Some(Command::Poll { rescan: false })));
        assert!(matches!(parse_stdin_command("rescan"), Some(Command::Poll { rescan: true })));
    }
}
