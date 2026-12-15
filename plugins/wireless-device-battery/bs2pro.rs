// SPDX-License-Identifier: GPL-3.0-or-later
//! Flydigi BS2 Pro Bluetooth HID: fixed presets and host-driven smart cooling.
use batteryhub::device::colls_of;
use batteryhub::drivers::sdi::container_of_interface;
use batteryhub::hid::{HidColl, HidDev};
use std::sync::{Arc, Mutex};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::mpsc::{self, SyncSender, TryRecvError};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};
use super::escape_json;

pub const ID: (u16, u16) = (0x37d7, 0x1002);

pub fn interfaces() -> impl Iterator<Item = (String, HidColl)> {
    colls_of(ID.0, ID.1).into_iter().filter_map(|c| {
        if (c.page(), c.usage(), c.in_len(), c.out_len()) != (0xffa0, 0xff, 25, 25)
            || !c.path.to_ascii_lowercase().contains("{00001812-0000-1000-8000-00805f9b34fb}") {
            return None;
        }
        let id = container_of_interface(&c.path)?;
        Some((format!("bt:{id}"), c))
    })
}

fn payload(report: &[u8], cmd: u8, size: usize) -> Option<&[u8]> {
    if report.len() != 25 || report[..5] != [1, 0x5a, 0xa5, cmd, (size + 2) as u8] { return None; }
    let end = size + 5;
    let sum = report[3..end].iter().fold(0u8, |sum, &b| sum.wrapping_add(b));
    (sum == report[end]).then_some(&report[5..end])
}

#[derive(Clone, Copy, Debug, PartialEq)]
struct Status {
    gear: u8, // 0 = smart, 1..4 = fixed presets
    fixed_gear: u8,
    rpm: u16,
    target: u16,
    limit: u8,
    running: bool,
}

fn heartbeat(report: &[u8]) -> Option<Status> {
    let b = payload(report, 0xef, 9)?;
    if b[0] & 0x88 != 8 { return None; } // BLE link, not factory test mode
    let smart = b[1] & 1 != 0;
    let rpm = u16::from_le_bytes([b[3],b[4]]);
    let target = u16::from_le_bytes([b[5],b[6]]);
    if rpm > 5000 || target > 4000 { return None; }
    Some(Status {
        gear: if smart { 0 } else { ((b[0] >> 1) & 3) + 1 },
        fixed_gear: ((b[0] >> 1) & 3) + 1,
        rpm, target,
        limit: match (b[0] >> 5) & 3 { 3 => 4, 2 => 3, 1 => 2, _ => 0 },
        running: b[0] & 1 == 0,
    })
}

fn presets(report: &[u8]) -> Option<[u16; 4]> {
    let b = payload(report, 0x27, 8)?;
    Some(std::array::from_fn(|i| u16::from_le_bytes([b[i * 2], b[i * 2 + 1]])))
}

impl Status {
    fn selector(self, gear: u8, speeds: &[u16; 4]) -> Option<[u8; 7]> {
        if !self.running || !(1..=4).contains(&gear) || gear > self.limit { return None; }
        let rpm = speeds[usize::from(gear - 1)];
        // Command 08 selects a preset without editing it.
        (1300..=self.maximum_rpm()).contains(&rpm).then_some([2, 90, 165, 8, 3, gear, 11 + gear])
    }

    fn maximum_rpm(self) -> u16 {
        [0, 0, 2700, 3300, 4000][self.limit as usize]
    }

    fn fallback(self, preferred: u8, speeds: &[u16; 4]) -> Option<u8> {
        if self.selector(preferred, speeds).is_some() { return Some(preferred); }
        (1..=4).filter(|&gear| self.selector(gear, speeds).is_some())
            .max_by_key(|&gear| speeds[usize::from(gear - 1)])
    }

    fn automatic_target(self, temperature: i16) -> Option<u16> {
        let max = self.maximum_rpm();
        if !self.running || max < 1700 { return None; }
        let progress = u16::try_from(temperature.clamp(50, 85) - 50).ok()?;
        Some(1700 + ((u32::from(max - 1700) * u32::from(progress) / 35) as u16 / 50) * 50)
    }

    fn confirms(self, gear: u8, expected: u16) -> bool {
        self.running && self.gear == gear && self.target == expected
    }
}

pub struct Selection {
    pub gear: u8,
    pub expected_rpm: u16,
    pub temperature: Option<i16>,
    pub preferred_gear: Option<u8>,
    pub request: u64,
    pub expires_ms: u64,
}

#[derive(Clone, Copy)]
pub struct Temperature {
    pub celsius: i16,
    pub expires_ms: u64,
}

fn is_fresh(expires_ms: u64) -> bool {
    let now = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_millis();
    (now..=now + 5_000).contains(&u128::from(expires_ms))
}

fn valid_temperature(sample: Option<Temperature>) -> Option<i16> {
    sample.filter(|t| is_fresh(t.expires_ms)).map(|t| t.celsius)
}

impl Selection {
    fn fresh(&self) -> bool {
        is_fresh(self.expires_ms)
    }

    fn is_smart_enable(&self) -> bool {
        self.gear == 0 && self.temperature.is_some() && self.preferred_gear.is_none()
    }

    fn is_smart_disable(&self) -> bool {
        self.gear == 0 && self.temperature.is_none() && self.preferred_gear.is_some()
    }

    pub fn result(&self, key: &str, confirmed: bool) {
        println!(r#"{{"coolerKey":"{}","requestId":{},"confirmed":{}}}"#, escape_json(key), self.request, confirmed);
    }
}

pub struct Monitor {
    pub path: String,
    pub commands: SyncSender<Selection>,
    pub temperature: Arc<Mutex<Option<Temperature>>>,
    stop: Arc<AtomicBool>,
    worker: Option<std::thread::JoinHandle<()>>,
}

fn report(key: &str, state: Option<Status>, speeds: [u16;4], owned: Option<u8>) {
    let key = escape_json(key);
    if let Some(s) = state {
        let allowed = [1,2,3,4].map(|gear| s.selector(gear, &speeds).is_some());
        let back = s.fallback(owned.unwrap_or(s.fixed_gear), &speeds).unwrap_or(0);
        println!(r#"{{"coolerKey":"{key}","cooler":{{"rpm":{},"targetRpm":{},"gear":{},"running":{},"presets":{:?},"allowed":{:?},"smartSupported":{},"smartManaged":{},"returnGear":{}}}}}"#,
            s.rpm, s.target, s.gear, s.running, speeds, allowed, back != 0, owned.is_some() && s.gear == 0, back);
    } else {
        println!(r#"{{"coolerKey":"{key}","cooler":null}}"#);
    }
}

// read_raw returns None both on timeout and on immediate I/O failure after unplug.
fn read_status(device: &HidDev, timeout: u32) -> Option<Status> {
    match device.read_raw(timeout) {
        Some(report) => heartbeat(&report),
        None => {
            std::thread::sleep(Duration::from_millis(40));
            None
        }
    }
}

fn read_presets(device: &HidDev) -> Option<[u16;4]> {
    device.ask(&[2, 90, 165, 0x27, 2, 0x29], 400, presets)
}

// Only a new status report can confirm a requested change. The rotor itself
// takes several seconds to catch up; its measured speed is never substituted.
fn select(device: &HidDev, key: &str, s: Status, speeds: &mut [u16;4], req: &Selection, owned: Option<u8>) -> bool {
    if !req.fresh() || s.selector(req.gear, speeds).is_none() { return false; }
    let Some(current) = read_presets(device) else {return false};
    let previous = std::mem::replace(speeds, current);
    if previous != current || !req.fresh() { return false; }
    let Some(frame) = s.selector(req.gear, speeds) else {return false};
    let expected = speeds[usize::from(req.gear - 1)];
    if expected != req.expected_rpm { return false; }
    let ack = device.ask(&frame, 500, |r| payload(r, 8, 1).map(|p| p[0]));
    if ack != Some(1) {return false;}
    let deadline = Instant::now() + Duration::from_millis(1500);
    while Instant::now() < deadline {
        if let Some(next) = read_status(device, 300) {
            report(key, Some(next), *speeds, owned);
            if next.confirms(req.gear, expected) { return true; }
        }
    }
    false
}

fn write_target(device: &HidDev, rpm: u16) -> bool {
    let [lo, hi] = rpm.to_le_bytes();
    let frame = [2, 90, 165, 0x21, 4, lo, hi, 0x25u8.wrapping_add(lo).wrapping_add(hi)];
    device.ask(&frame, 350, |r| payload(r, 0x21, 1).map(|p| p[0])) == Some(1)
}

fn restore_fixed(device: &HidDev, s: Status, speeds: &[u16; 4], gear: u8) -> bool {
    let Some(frame) = s.fallback(gear, speeds).and_then(|g| s.selector(g, speeds)) else { return false };
    device.ask(&frame, 350, |r| payload(r, 8, 1).map(|p| p[0])) == Some(1)
}

fn enter_smart(device: &HidDev, key: &str, speeds: &[u16; 4], target: u16, back: u8, stopping: &AtomicBool) -> bool {
    // Never enter without a valid nonzero target and a known fixed fallback.
    let enter = device.ask(&[2, 90, 165, 0x23, 2, 0x25], 350, |r| payload(r, 0x23, 1).map(|p| p[0]));
    if enter != Some(1) || !write_target(device, target) { return false; }
    let deadline = Instant::now() + Duration::from_millis(1400);
    while !stopping.load(Ordering::Acquire) && Instant::now() < deadline {
        if let Some(next) = read_status(device, 300) {
            if next.confirms(0, target) {
                report(key, Some(next), *speeds, Some(back));
                return true;
            }
        }
    }
    false
}

impl Monitor {
    pub fn start(key: String, c: HidColl) -> Option<Self> {
        let (commands, rx) = mpsc::sync_channel::<Selection>(1);
        let temperature = Arc::new(Mutex::new(None));
        let sample = temperature.clone();
        let stop = Arc::new(AtomicBool::new(false));
        let stopping = stop.clone();
        let path = c.path.clone();
        let worker = std::thread::Builder::new().name("bs2pro".into()).spawn(move || {
            let mut online = false;
            let mut owned = None;
            let mut retry_fixed = false;
            let mut refresh_target = Instant::now();
            let mut last_commanded: Option<u16> = None;
            let mut write_failures = 0;
            while !stopping.load(Ordering::Acquire) {
                let handle = HidDev::open(&c);
                let writable = handle.is_some();
                if let Some(d) = handle.or_else(|| HidDev::open_read_only(&c)) {
                    let mut speeds = [0;4];
                    let mut refresh = Instant::now();
                    let mut last = Instant::now();
                    let mut previous_gear = None;
                    let mut last_status = None;
                    while !stopping.load(Ordering::Acquire) && last.elapsed() < Duration::from_secs(2) {
                        let Some(s) = read_status(&d, 500) else {continue};
                        last = Instant::now();
                        last_status = Some(s);
                        if writable && (last >= refresh || previous_gear != Some(s.gear)) {
                            if let Some(next) = read_presets(&d) { speeds = next; }
                            refresh = last + Duration::from_secs(15);
                            previous_gear = Some(s.gear);
                        }
                        if s.gear != 0 {
                            owned = None;
                            retry_fixed = false;
                            write_failures = 0;
                        }
                        match rx.try_recv() {
                            Err(TryRecvError::Disconnected) => break,
                            Ok(req) if writable && req.is_smart_enable() => {
                                let ok = if let (Some(target), Some(back)) = (
                                    req.temperature.and_then(|t| s.automatic_target(t)), s.fallback(s.gear, &speeds)
                                ) && s.gear != 0 && req.fresh() && !stopping.load(Ordering::Acquire) {
                                    *sample.lock().unwrap() = Some(Temperature { celsius: req.temperature.unwrap(), expires_ms: req.expires_ms });
                                    owned = Some(back);
                                    let entered = enter_smart(&d, &key, &speeds, target, back, &stopping);
                                    if entered {
                                        last_commanded = Some(target);
                                        refresh_target = Instant::now() + Duration::from_millis(750);
                                        // A concurrent shutdown may occur before another heartbeat.
                                        last_status = Some(Status { gear: 0, target, ..s });
                                    } else {
                                        retry_fixed = true;
                                        restore_fixed(&d, s, &speeds, back);
                                    }
                                    entered
                                } else { false };
                                req.result(&key, ok);
                                if !ok { eprintln!("BS2 Pro: smart mode not confirmed"); }
                                last = Instant::now();
                                online = true;
                                continue;
                            }
                            Ok(req) if writable && req.is_smart_disable() => {
                                let target_gear = req.preferred_gear.or(owned).unwrap_or(s.fixed_gear);
                                let selected = if req.fresh() && !stopping.load(Ordering::Acquire) && (1..=4).contains(&target_gear) {
                                    s.selector(target_gear, &speeds).is_some_and(|frame|
                                        d.ask(&frame, 350, |r| payload(r, 8, 1).map(|p| p[0])) == Some(1))
                                } else { false };
                                let deadline = Instant::now() + Duration::from_millis(1200);
                                let mut confirmed = false;
                                while selected && !stopping.load(Ordering::Acquire) && Instant::now() < deadline {
                                    if let Some(next) = read_status(&d, 250) {
                                        report(&key, Some(next), speeds, None);
                                        if next.confirms(target_gear, speeds[usize::from(target_gear - 1)]) {
                                            confirmed = true;
                                            break;
                                        }
                                    }
                                }
                                if confirmed { owned = None; retry_fixed = false; }
                                req.result(&key, confirmed);
                                last = Instant::now();
                                online = true;
                                continue;
                            }
                            Ok(req) => {
                                let ok = writable && !stopping.load(Ordering::Acquire) && select(&d, &key, s, &mut speeds, &req, owned);
                                if ok { owned = None; retry_fixed = false; }
                                req.result(&key, ok);
                                if !ok { eprintln!("BS2 Pro: gear {} not confirmed", req.gear); }
                                last = Instant::now();
                                online = true;
                                continue;
                            }
                            Err(TryRecvError::Empty) => (),
                        }
                        if owned.is_some() && writable && s.gear == 0 && last >= refresh_target {
                            let target = valid_temperature(*sample.lock().unwrap()).and_then(|t| s.automatic_target(t));
                            // Once the lease is lost, finish returning to fixed mode even if a sample arrives later.
                            if let Some(rpm) = target.filter(|_| !retry_fixed) {
                                let updated = last_commanded.is_none_or(|old| old.abs_diff(rpm) >= 100)
                                    || s.target == 0 || s.target > s.maximum_rpm();
                                if updated {
                                    if write_target(&d, rpm) {
                                        last_commanded = Some(rpm);
                                        write_failures = 0;
                                    } else {
                                        write_failures += 1;
                                        if write_failures >= 2 {
                                            eprintln!("BS2 Pro: temperature target not accepted; returning to a cooling preset");
                                            retry_fixed = true;
                                        }
                                    }
                                }
                            } else if s.running && s.limit != 0 {
                                if !retry_fixed { eprintln!("BS2 Pro: temperature unavailable; returning to a cooling preset"); }
                                retry_fixed = true;
                                restore_fixed(&d, s, &speeds, 0);
                            }
                            refresh_target = Instant::now() + Duration::from_millis(750);
                        }
                        report(&key, Some(s), speeds, owned);
                        online = true;
                    }
                    if let (Some(back), Some(s)) = (owned, last_status) && writable {
                        // On an orderly exit restore the previous fixed preset. On an I/O
                        // failure retain ownership so the lease can expire after reconnecting.
                        if stopping.load(Ordering::Acquire) {
                            restore_fixed(&d, s, &speeds, back);
                        } else { retry_fixed = true; }
                    }
                }
                if stopping.load(Ordering::Acquire) { break; }
                if online { report(&key, None, [0; 4], None); online = false; }
                match rx.recv_timeout(Duration::from_millis(600)) {
                    Err(mpsc::RecvTimeoutError::Disconnected) => break,
                    Ok(req) => req.result(&key, false),
                    _ => (),
                }
            }
        }).ok()?;
        Some(Self { path, commands, temperature, stop, worker: Some(worker) })
    }

    pub fn request_stop(&self) {
        self.stop.store(true, Ordering::Release);
    }
}

impl Drop for Monitor {
    fn drop(&mut self) {
        self.request_stop();
        if let Some(worker) = self.worker.take() { let _ = worker.join(); }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const SMART: [u8; 25] = [1,90,165,239,11,110,7,5,164,6,152,6,90,178,200,0,0,0,0,0,0,0,0,0,0];
    const PRESETS: [u8; 25] = [1,90,165,39,10,164,6,96,9,184,11,160,15,182,0,0,0,0,0,0,0,0,0,0,0];

    #[test]
    fn bs2_heartbeat_distinguishes_smart_from_gear_and_tachometer_from_target() {
        let s = heartbeat(&SMART).unwrap();
        assert_eq!((s.gear, s.rpm, s.target, s.limit), (0,1700,1688,4));
        let mut fixed = SMART;
        fixed[5] = 108;
        fixed[6] = 6;
        fixed[10..12].copy_from_slice(&3000u16.to_le_bytes());
        fixed[14] = 234;
        let f = heartbeat(&fixed).unwrap();
        assert_eq!((f.gear, f.rpm, f.target), (3,1700,3000));
        assert!(f.confirms(3,3000));
        assert!(!s.confirms(3,1688));
        assert!(!f.confirms(2,3000));
        assert!(!f.confirms(3,3300));
        assert!(heartbeat(&fixed[..14]).is_none());
        fixed[9] ^= 1;
        assert!(heartbeat(&fixed).is_none());
        assert!(heartbeat(&PRESETS).is_none());
    }

    #[test]
    fn smart_curve_respects_power_and_requires_a_live_device() {
        let mut s = heartbeat(&SMART).unwrap();
        assert_eq!(s.automatic_target(35), Some(1700));
        assert_eq!(s.automatic_target(85), Some(4000));
        assert!(s.automatic_target(72) > s.automatic_target(58));
        s.limit = 2;
        assert_eq!(s.automatic_target(125), Some(2700));
        assert_eq!(s.fallback(4, &[1700, 2400, 3000, 4000]), Some(2));
        s.limit = 0;
        assert!(s.automatic_target(85).is_none());
        s.running = false;
        assert!(s.fallback(1, &[1700, 2400, 3000, 4000]).is_none());
        assert!(valid_temperature(Some(Temperature { celsius: 95, expires_ms: 0 })).is_none());
    }

    #[test]
    fn smart_enable_and_disable_requests_have_distinct_worker_routes() {
        let enable = Selection {
            gear: 0, expected_rpm: 0, temperature: Some(60), preferred_gear: None, request: 1, expires_ms: u64::MAX,
        };
        let disable = Selection {
            gear: 0, expected_rpm: 0, temperature: None, preferred_gear: Some(2), request: 2, expires_ms: u64::MAX,
        };

        assert!(enable.is_smart_enable());
        assert!(!enable.is_smart_disable());
        assert!(!disable.is_smart_enable());
        assert!(disable.is_smart_disable());
    }

    #[test]
    fn bs2_selects_only_powered_existing_presets_without_setting_their_speed() {
        let mut s = heartbeat(&SMART).unwrap();
        let p = presets(&PRESETS).unwrap();
        assert_eq!(p, [1700,2400,3000,4000]);
        assert_eq!(s.selector(3, &p).unwrap(), [2,90,165,8,3,3,14]);
        for id in [0,5,255] { assert!(s.selector(id, &p).is_none()); }
        s.limit = 2;
        assert!(s.selector(3, &p).is_none());
        assert!(s.selector(2, &p).is_some());
        s.running = false;
        assert!(s.selector(1, &p).is_none());
        assert!(presets(&SMART).is_none());
        assert!(presets(&PRESETS[..14]).is_none());
    }
}
