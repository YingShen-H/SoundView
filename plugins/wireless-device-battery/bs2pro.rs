// SPDX-License-Identifier: GPL-3.0-or-later
//! Flydigi BS2 Pro Bluetooth HID. The only control is SELECT (no speed or curve writes).
use batteryhub::device::colls_of;
use batteryhub::drivers::sdi::container_of_interface;
use batteryhub::hid::{HidColl, HidDev};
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
        let max = [0, 0, 2700, 3300, 4000][self.limit as usize];
        // Command 08 takes a one-based gear only. Never use 26 (edits the preset)
        // or 23 (requires the station to supply an active temperature curve).
        (1300..=max).contains(&rpm).then_some([2, 90, 165, 8, 3, gear, 11 + gear])
    }

    fn confirms(self, gear: u8, expected: u16) -> bool {
        self.running && self.gear == gear && self.target == expected
    }
}

pub struct Selection {
    pub gear: u8,
    pub expected_rpm: u16,
    pub request: u64,
    pub expires_ms: u64,
}

impl Selection {
    fn fresh(&self) -> bool {
        let now = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_millis();
        (now..=now + 5_000).contains(&u128::from(self.expires_ms))
    }

    pub fn result(&self, key: &str, confirmed: bool) {
        println!(r#"{{"coolerKey":"{}","requestId":{},"confirmed":{}}}"#, escape_json(key), self.request, confirmed);
    }
}

pub struct Monitor {
    pub path: String,
    pub commands: SyncSender<Selection>,
}

fn report(key: &str, state: Option<Status>, speeds: [u16;4]) {
    let key = escape_json(key);
    if let Some(s) = state {
        let allowed = [1,2,3,4].map(|gear| s.selector(gear, &speeds).is_some());
        println!(r#"{{"coolerKey":"{key}","cooler":{{"rpm":{},"targetRpm":{},"gear":{},"running":{},"presets":{:?},"allowed":{:?}}}}}"#,
            s.rpm, s.target, s.gear, s.running, speeds, allowed);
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
fn select(device: &HidDev, key: &str, s: Status, speeds: &mut [u16;4], req: &Selection) -> bool {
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
            report(key, Some(next), *speeds);
            if next.confirms(req.gear, expected) { return true; }
        }
    }
    false
}

impl Monitor {
    pub fn start(key: String, c: HidColl) -> Option<Self> {
        let (commands, rx) = mpsc::sync_channel::<Selection>(1);
        let path = c.path.clone();
        // One bounded reader per matched physical device. It never triggers a
        // general battery scan or writes a sample to battery history.
        std::thread::Builder::new().name("bs2pro".into()).spawn(move || {
            let mut online = false;
            loop {
                let handle = HidDev::open(&c);
                let writable = handle.is_some();
                if let Some(d) = handle.or_else(|| HidDev::open_read_only(&c)) {
                    let mut speeds = [0;4];
                    let mut refresh = Instant::now();
                    let mut last = Instant::now();
                    let mut previous_gear = None;
                    while last.elapsed() < Duration::from_secs(2) {
                        let Some(s) = read_status(&d, 650) else {continue};
                        last = Instant::now();
                        if writable && (last >= refresh || previous_gear != Some(s.gear)) {
                            speeds = read_presets(&d).unwrap_or_default();
                            refresh = last + Duration::from_secs(15);
                            previous_gear = Some(s.gear);
                        }
                        match rx.try_recv() {
                            Err(TryRecvError::Disconnected) => return,
                            Err(TryRecvError::Empty) => report(&key, Some(s), speeds),
                            Ok(req) => {
                                let ok = writable && select(&d, &key, s, &mut speeds, &req);
                                req.result(&key, ok);
                                if !ok { eprintln!("BS2 Pro: gear {} not confirmed", req.gear); }
                                last = Instant::now();
                            }
                        }
                        online = true;
                    }
                }
                if online {report(&key, None, [0;4]);online = false;}
                match rx.recv_timeout(Duration::from_secs(2)) {
                    Err(mpsc::RecvTimeoutError::Disconnected) => return,
                    Ok(req) => req.result(&key, false),
                    _ => (),
                }
            }
        }).ok()?;
        Some(Self {path, commands})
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
