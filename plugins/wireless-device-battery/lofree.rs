// SPDX-License-Identifier: GPL-3.0-or-later
//! Lofree keyboard receivers. Protocol descriptions: HaloBattery LofreeProvider (Flow/Hyzen),
//! myfinder-device-battery lofree_flow.json and the Lofree Control HUB. See the plugin README.
use crate::device::{DeviceKind, DeviceStatus, PollContext};
use crate::drivers::compx;
use crate::hid::{self, HidColl, HidDev};

// Neither the shared Apple VID/PID nor the generic product name identifies a model.
const FLOW: [(u16, u16, &str); 2] = [
    (0x05ac, 0x024f, "lofree:flow:05ac:024f"),
    (0x3554, 0xfa0a, "lofree:flow:3554:fa0a"),
];

fn flow_control(c: &HidColl, product: &str) -> bool {
    FLOW.iter().any(|&(vid, pid, _)| (c.vid, c.pid) == (vid, pid))
        && product.trim().eq_ignore_ascii_case("2.4G Wireless Receiver")
        && (c.page(), c.usage(), c.in_len(), c.out_len()) == (0xff02, 2, 17, 17)
        && matches!(c.iface, 1 | -1)
}

fn flow_request(cmd: u8) -> [u8; 17] {
    let mut request = compx::request(cmd);
    request[5] = 0x80; // keyboard selector
    request[16] = compx::checksum(&request);
    request
}

fn flow_online(r: &[u8]) -> Option<bool> {
    if r.len() != 17 || r[2] != 0 || r == flow_request(compx::CMD_STATUS) { return None; }
    compx::parse_status(r)
}

fn flow_power(r: &[u8]) -> Option<(i32, bool, i32)> {
    if r.len() != 17 || r[2] != 0 || r == flow_request(compx::CMD_POWER) { return None; }
    // Some Flow firmware reports 2 at full charge. Only 1 means actively charging.
    if r[0] != 8 || r[1] != compx::CMD_POWER || r[16] != compx::checksum(r) || r[6] > 100 {
        return None;
    }
    Some((i32::from(r[6]), r[7] == 1, i32::from(u16::from_be_bytes([r[8], r[9]]))))
}

fn keyboard(c: &HidColl, name: &str, reading: Option<(i32, bool, i32)>) -> DeviceStatus {
    let (percent, charging, millivolts) = reading.unwrap_or((-1, false, 0));
    DeviceStatus {
        name: name.into(), kind: DeviceKind::Keyboard, via: "2.4 GHz receiver".into(),
        hw: Some((c.vid, c.pid)), connected: reading.is_some(), asleep: reading.is_none(),
        percent, charging, millivolts, grace_sec: 1800,
        ..Default::default()
    }
}

fn read_flow(c: &HidColl) -> Option<DeviceStatus> {
    let d = HidDev::open(c)?;
    let online = d.ask(&flow_request(compx::CMD_STATUS), 300, flow_online)?;
    let reading = if online {
        Some(d.ask(&flow_request(compx::CMD_POWER), 800, flow_power)?)
    } else { None };
    Some(keyboard(c, "Lofree Flow Lite", reading))
}

// The Hyzen 2.4G receiver wraps each query in a separate START/END transaction.
const HYZEN: (u16, u16) = (0x388d, 0x0025);
const HYZEN_CABLE: (u16, u16) = (0x388d, 0x0024);

fn hyzen_control(c: &HidColl) -> bool {
    (c.vid, c.pid) == HYZEN && (c.page(), c.usage(), c.out_len()) == (0xff1c, 0x92, 32)
        && matches!(c.in_len(), 32 | 64)
}

fn hyzen_value(r: &[u8], cmd: u8) -> Option<u8> {
    (r.len() >= 9 && r[0] == 4 && (r[3] == cmd || r[3] == 0) && r[5..7] == [0, 0]).then(|| r[8])
}

fn hyzen_command(d: &HidDev, cmd: u8) -> Option<u8> {
    let send = |code, timeout| {
        let mut frame = [0u8; 32];
        frame[0] = 4;
        frame[3] = code;
        d.write_timeout(&frame, timeout)
    };
    let ack = |code, ms| d.listen(ms, |r| (r.len() >= 4 && r[0] == 4 && r[3] == code).then_some(()));
    d.flush();
    let reply = if send(1, 150) && ack(1, 500).is_some() && send(cmd, 150) {
        d.listen(800, |r| hyzen_value(r, cmd))
    } else { None };
    // Close even when the receiver timed out part-way through the query.
    if !send(2, 150) { return None; }
    ack(2, 250);
    reply
}

fn read_hyzen(c: &HidColl) -> Option<DeviceStatus> {
    let d = HidDev::open(c)?;
    let reading = if hyzen_command(&d, 0xaa)? == 0 {
        None
    } else {
        // Hyzen reports no charging flag via this protocol.
        let level = hyzen_command(&d, 0x1a)?;
        if level > 100 { return None; }
        Some((i32::from(level), false, 0))
    };
    Some(keyboard(c, "Lofree Hyzen", reading))
}

pub fn poll(ctx: &mut PollContext) {
    for (vid, pid, key) in FLOW {
        ctx.poll_receivers(vid, pid, key, |c| flow_control(c, &hid::product_string(c)), read_flow);
    }
    if !ctx.colls.iter().any(|c| (c.vid, c.pid) == HYZEN_CABLE) {
        ctx.poll_receivers(HYZEN.0, HYZEN.1, "lofree:hyzen:388d:0025", hyzen_control, read_hyzen);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn flow(vid: u16, pid: u16) -> HidColl {
        HidColl { vid, pid, iface: 1, usage_page: 0xff02, usage_id: 2, input_len: 17, output_len: 17, ..Default::default() }
    }

    #[test]
    fn lofree_matches_both_receiver_revisions_but_not_shared_ids_alone() {
        let product = "2.4G Wireless Receiver";
        for (vid, pid) in [(0x05ac, 0x024f), (0x3554, 0xfa0a)] {
            let c = flow(vid, pid);
            assert!(flow_control(&c, product));
            assert!(!flow_control(&c, "Apple Keyboard"));
            assert!(!flow_control(&c, "Flow100@Lofree"));
            assert!(!flow_control(&HidColl { usage_page: 0xff60, usage_id: 0x61, ..c.clone() }, product));
            assert!(!flow_control(&HidColl { input_len: 20, output_len: 20, ..c.clone() }, product));
            assert!(!flow_control(&HidColl { usage_page: 1, usage_id: 6, ..c }, product));
        }
        assert!(!flow_control(&flow(0x3554, 0xfa09), product));
    }

    #[test]
    fn lofree_oe021_status_power_and_charge_frames() {
        assert_eq!(flow_request(3), [8, 3, 0, 0, 0, 128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xca]);
        assert_eq!(flow_request(4), [8, 4, 0, 0, 0, 128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xc9]);
        let off = [8, 3, 0, 0, 0, 129, 0, 35, 113, 46, 0, 0, 0, 0, 0, 0, 7];
        assert_eq!(flow_online(&off), Some(false));
        assert_eq!(flow_online(&[8, 3, 0, 0, 0, 129, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 200]), Some(true));
        let power = [8, 4, 0, 0, 0, 132, 35, 0, 14, 104, 0, 0, 0, 0, 0, 0, 44];
        assert_eq!(flow_power(&power), Some((35, false, 3688)));
        assert_eq!(flow_power(&[8, 4, 0, 0, 0, 132, 48, 1, 0, 0, 0, 0, 0, 0, 0, 0, 148]), Some((48, true, 0)));
        let mut unrelated = power;
        unrelated[0] = 9;
        unrelated[16] = compx::checksum(&unrelated);
        assert_eq!(flow_power(&unrelated), None);
        let mut corrupted = power;
        corrupted[6] = 70;
        assert_eq!(flow_power(&corrupted), None);
        assert_eq!(flow_power(&power[..16]), None);
        assert_eq!(flow_power(&off), None);
        assert_eq!(flow_power(&flow_request(4)), None);
        assert_eq!(flow_online(&flow_request(3)), None);
        assert_eq!(flow_power(&[8, 4, 1, 0, 0, 132, 35, 0, 14, 104, 0, 0, 0, 0, 0, 0, 43]), None);
        assert_eq!(flow_power(&[8, 4, 0, 0, 0, 132, 101, 0, 0, 0, 0, 0, 0, 0, 0, 0, 96]), None);
    }

    #[test]
    fn lofree_full_is_a_valid_reading_not_an_active_charge() {
        assert_eq!(flow_power(&[8, 4, 0, 0, 0, 132, 100, 2, 0, 0, 0, 0, 0, 0, 0, 0, 95]), Some((100, false, 0)));
        assert_eq!(flow_power(&[8, 4, 0, 0, 0, 132, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 196]), Some((0, true, 0)));
    }

    #[test]
    fn lofree_hyzen_ignores_cable_and_unrelated_frames() {
        let mut c = HidColl { vid: 0x388d, pid: 0x0025, usage_page: 0xff1c, usage_id: 0x92, input_len: 32, output_len: 32, ..Default::default() };
        assert!(hyzen_control(&c));
        c.pid = 0x0024;
        assert!(!hyzen_control(&c));
        c.pid = 0x0003;
        assert!(!hyzen_control(&c));
        let mut frame = [0; 32];
        frame[0] = 4;
        frame[3] = 0x1a;
        frame[8] = 73;
        assert_eq!(hyzen_value(&frame, 0x1a), Some(73));
        assert_eq!(hyzen_value(&frame, 0xaa), None);
        assert_eq!(hyzen_value(&frame[..8], 0x1a), None);
        frame[5] = 1;
        assert_eq!(hyzen_value(&frame, 0x1a), None);
    }
}
