// SPDX-License-Identifier: GPL-3.0-or-later
//! 飞智 DInput V1：只查询设备信息，不接管输入或修改配置。
//! 型号及命令：https://github.com/libsdl-org/SDL/blob/main/src/joystick/hidapi/SDL_hidapi_flydigi.c
//! 电量分档：https://github.com/s0ng1v/Octans/blob/d0e917eacb08c1b0a9c850f801d33c19a9ad2788/engine/family_request.c#L2160
//! 旧款型号：https://github.com/pipe01/flydigictl/blob/master/pkg/commands/info.go
use crate::device::{DeviceKind, DeviceStatus};
use crate::hid::{HidColl, HidDev};

fn supported(c: &HidColl, product: &str) -> bool {
    // 只允许手柄厂商命令集合，不碰 Xbox 兼容接口、鼠标、游戏输入和固件接口。
    if !matches!(c.vid, 0x04b4 | 0x04b5) || !(0x2410..=0x2415).contains(&c.pid)
        || (c.page(), c.usage(), c.in_len()) != (0xffa0, 1, 32)
        || !matches!(c.out_len(), 12 | 32) || c.path.to_ascii_lowercase().contains("&col02")
    {
        return false;
    }
    let name = product.trim().to_ascii_lowercase();
    let flydigi = name.starts_with("flydigi") || name.starts_with("controller (flydigi")
        || name.starts_with("飞智");
    let direwolf3 = name == "flydigi direwolf 3" && (c.vid, c.pid) == (0x04b4, 0x2412);
    flydigi && !name.contains("bs2") && !name.contains("散热")
        && (c.iface == 2 || (c.iface == 1 && direwolf3))
}

fn parse(r: &[u8]) -> Option<DeviceStatus> {
    // 操作帧也可能在第 15 偏移处碰巧出现 EC，必须排除 FE 流量。
    if r.len() != 32 || r[0] != 4 || r[1] == 0xfe || r[15] != 0xec { return None; }
    let name = match r[3] {
        19 => "Flydigi Apex 2",
        24 | 26 | 29 => "Flydigi Apex 3",
        84 => "Flydigi Apex 4",
        20 | 21 | 23 => "Flydigi Vader 2",
        22 => "Flydigi Vader 2 Pro",
        28 => "Flydigi Vader 3",
        80 | 81 => "Flydigi Vader 3 Pro",
        85 | 91 | 105 => "Flydigi Vader 4 Pro",
        25 | 27 => "Flydigi Direwolf",
        82 => "Flydigi Direwolf 2",
        95 => "Flydigi Direwolf 3",
        _ => return None,
    };
    let via = match r[13] {
        0 => "2.4 GHz receiver",
        1 => "USB cable",
        _ => "DInput",
    };
    let raw = r[11];
    let (percent, charging, full) = match raw {
        // 初代冰原狼的空值不表示耗尽。只有充电状态时也不生成虚假读数。
        0 if r[3] == 25 && r[12] == 2 => (-1, false, false),
        0..=5 => (i32::from(raw) * 20, false, false),
        0x10 => (-1, true, false),
        0x11..=0x15 => (i32::from(raw & 15) * 20, true, false),
        0x20..=0x25 => (100, false, true),
        98..=114 => (i32::from(raw - 98) * 100 / 16, false, false),
        _ => (-1, false, false),
    };
    Some(DeviceStatus {
        name: name.into(), kind: DeviceKind::Gamepad, via: via.into(), percent, charging, full,
        ..Default::default()
    })
}

pub(super) fn read(c: &HidColl, product: &str) -> Option<DeviceStatus> {
    if !supported(c, product) { return None; }
    // BatteryHub 按集合的实际输出长度补零，过滤夹杂的输入帧并统一限制等待时间。
    let mut status = HidDev::open(c)?.ask(&[0x05, 0xec], 500, parse)?;
    status.vid = c.vid;
    status.hw = Some((c.vid, c.pid));
    Some(status)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_explicit_flydigi_vendor_collection_can_be_queried() {
        let pad = HidColl { vid: 0x04b4, pid: 0x2412, iface: 2, usage_page: 0xffa0, usage_id: 1,
            input_len: 32, output_len: 32, ..Default::default() };
        let name = "Flydigi 2.4G Android";
        assert!(supported(&pad, name));
        assert!(supported(&HidColl { vid: 0x04b5, pid: 0x2413, ..pad.clone() }, "飞智 八爪鱼3"));
        assert!(!supported(&pad, "2.4G Android"));
        assert!(!supported(&pad, "Flydigi BS2PRO"));
        for c in [
            HidColl { vid: 0x045e, pid: 0x028e, ..pad.clone() },
            HidColl { pid: 0x2416, ..pad.clone() },
            HidColl { usage_page: 1, usage_id: 5, ..pad.clone() },
            HidColl { iface: 3, ..pad.clone() },
            HidColl { output_len: 0, ..pad.clone() },
            HidColl { path: "hid#mi_02&Col02".into(), ..pad },
        ] { assert!(!supported(&c, name)); }
    }

    fn frame(model: u8, power: u8) -> [u8; 32] {
        let mut bytes = [0; 32];
        bytes[..16].copy_from_slice(&[4, 0xff, 0xf0, model, 0, 1, 2, 3, 4, 0x35, 0x68, power, 2, 0, 2, 0xec]);
        bytes
    }

    #[test]
    fn apex3_and_other_v1_pads_preserve_reported_power_and_connection() {
        for id in [24, 26, 29] {
            let s = parse(&frame(id, 4)).unwrap();
            assert_eq!((s.name.as_str(), s.percent, s.via.as_str()), ("Flydigi Apex 3", 80, "2.4 GHz receiver"));
        }
        let mut wired = frame(85, 0x13);
        wired[13] = 1;
        let s = parse(&wired).unwrap();
        assert_eq!((s.percent, s.charging, s.full, s.via.as_str()), (60, true, false, "USB cable"));
        let s = parse(&frame(84, 0x25)).unwrap();
        assert_eq!((s.percent, s.charging, s.full), (100, false, true));
        assert_eq!(parse(&frame(22, 106)).unwrap().percent, 50);
    }

    #[test]
    fn unsupported_gauges_do_not_produce_false_percentages() {
        for (id, raw) in [(25, 0), (84, 0xff), (24, 0x30), (85, 0x0b)] {
            assert_eq!(parse(&frame(id, raw)).unwrap().percent, -1);
        }
        let s = parse(&frame(24, 0x10)).unwrap();
        assert!(s.charging && s.percent == -1);
    }

    #[test]
    fn input_noise_and_unidentified_replies_are_ignored() {
        assert!(parse(&frame(24, 3)[..16]).is_none());
        assert!(parse(&frame(0xf7, 3)).is_none());
        for (idx, bad) in [(0, 5), (1, 0xfe), (15, 0)] {
            let mut reply = frame(24, 3);
            reply[idx] = bad;
            assert!(parse(&reply).is_none());
        }
    }
}
