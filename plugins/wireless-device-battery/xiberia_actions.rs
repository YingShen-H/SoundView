// SPDX-License-Identifier: GPL-3.0-or-later
//! 西伯利亚 Actions 接收器：只按已核实的型号补充 BatteryHub 缺口。
//! 参照 https://github.com/wushuai0802/myfinder-device-battery/blob/91aed51a96ab5614ebc6822a850950285801df15/engine/families/builtin/xiberia_actions_4801.json
//! 复用 https://github.com/ferloom/Wireless-Device-Battery-Monitor/blob/2137a340ff11eed3028332d1a55cd2fdfa0ade3e/src/drivers/xiberia.rs
use crate::device::{DeviceKind, DeviceStatus};
use crate::hid::{HidColl, HidDev};
use super::xiberia;

fn command_collection(c: &HidColl) -> bool {
    c.page() == 0xff90 && c.usage() == 1 && c.in_len() == 64 && c.out_len() == 64
}

pub(super) fn name(c: &HidColl, product: &str) -> Option<String> {
    // 只取命令集合，避免把电话键、音量键和 FF82 数据集合重复列为耳机。
    let t7 = (c.vid, c.pid, c.page()) == (0x36f9, 0xf008, 0xff00)
        && c.usage() == 1 && c.in_len() == 64 && c.out_len() == 64;
    if !(command_collection(c) || t7) || !(c.vid == 0x36f9 || (c.vid, c.pid) == (0x10d6, 0x4801)) {
        return None;
    }
    let upper = product.trim().to_ascii_uppercase();
    let model = upper.strip_prefix("XIBERIA ").or_else(|| upper.strip_prefix("西伯利亚")).unwrap_or(&upper).trim();
    let label = model.strip_suffix(" WIRELESS 7.1").or_else(|| model.strip_suffix(" WIRELESS")).unwrap_or(model);
    let model = match label {
        // 10D6:4801 也用于 Bloody MR710、Dark Project HS6 PRO，不能仅按接收器编号认品牌。
        "MG-10" | "MG10" | "MG 10" | "MG_10" => "MG-10",
        "K02BS" | "WG500S" | "S21GS" | "K01S" | "K03S" => label,
        "K02S PRO" | "K05S" | "S21" | "T7" | "T7 GT" | "T10" | "K06S" if c.vid == 0x36f9 => label,
        "" if c.vid == 0x36f9 => match c.pid {
            0xf001 => "T10",
            0xf002 => "K06S",
            0xf008 => "T7",
            0xf016 | 0xc009 => "K03S",
            0xf039 => "S21GS",
            _ => return None,
        },
        _ => return None,
    };
    Some(format!("XIBERIA {model}"))
}

fn can_query(c: &HidColl, product: &str) -> bool {
    command_collection(c) && match (c.vid, c.pid) {
        (0x10d6, 0x4801) | (0x36f9, 0xc009) => product.trim().eq_ignore_ascii_case("XIBERIA K03S"),
        (0x36f9, 0xf039) => product.trim().eq_ignore_ascii_case("S21GS"),
        _ => false,
    }
}

fn battery(r: &[u8]) -> Option<(i32, bool, bool)> {
    // 排除接收器的固定 100%、请求回显及无法判定充电状态的回复。
    if r.len() != 64 { return None; }
    match r {
        [0x55, 0x65, level @ 1..=100, 3, ..] => Some((i32::from(*level), true, false)),
        _ => xiberia::parse_c001(r).map(|(level, full)| (level, false, full)),
    }
}

fn status(r: &[u8]) -> Option<i32> {
    if r.len() != 64 { return None; }
    xiberia::parse_status(r)
}

// 沿用 BatteryHub kraken_v3pro 的官方驱动避让方式；枚举失败时不占用接口。
fn hub_running() -> bool {
    use windows::Win32::System::Diagnostics::ToolHelp::{
        CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW, TH32CS_SNAPPROCESS,
    };
    unsafe {
        let Ok(snapshot) = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) else { return true };
        let mut entry = PROCESSENTRY32W { dwSize: size_of::<PROCESSENTRY32W>() as u32, ..Default::default() };
        let mut busy = Process32FirstW(snapshot, &mut entry).is_err();
        while !busy {
            let exe = crate::util::from_wide(&entry.szExeFile);
            busy = exe.eq_ignore_ascii_case("XIBERIA HUB.exe") || exe.eq_ignore_ascii_case("XIBERIA X HUB.exe");
            if busy || Process32NextW(snapshot, &mut entry).is_err() { break; }
        }
        let _ = windows::Win32::Foundation::CloseHandle(snapshot);
        busy
    }
}

pub(super) fn read(c: &HidColl, product: &str) -> Option<DeviceStatus> {
    let name = name(c, product)?;
    // MG-10 实机未应答；其他共享 VID/PID 的型号也不可套用 K03S 的命令。
    let active = can_query(c, product);
    if (!active && name != "XIBERIA MG-10") || hub_running() { return None; }
    let (percent, charging, full) = if active {
        let d = HidDev::open(c)?;
        d.ask(&[0x55, 0x65, 0x01], 200, battery)
            .or_else(|| d.ask(&[0x55, 0x10, 0x01], 200, status).map(|v| (v, false, false)))?
    } else {
        // 仅接受带在线标志的完整状态帧；无帧时保留空电量。
        (HidDev::open_read_only(c)?.listen(12, status)?, false, false)
    };
    Some(DeviceStatus {
        name,
        kind: DeviceKind::Headset,
        via: "2.4 GHz receiver".into(),
        hw: Some((c.vid, c.pid)),
        percent,
        charging,
        full,
        ..Default::default()
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn collection(vid: u16, pid: u16) -> HidColl {
        HidColl { vid, pid, usage_page: 0xff90, usage_id: 1, input_len: 64, output_len: 64, ..Default::default() }
    }

    #[test]
    fn shared_receiver_needs_the_product_and_headset_collection() {
        let mut c = collection(0x10d6, 0x4801);
        for product in ["MG-10", "mg10", "MG 10", "XIBERIA MG-10", "西伯利亚 MG10"] {
            assert_eq!(name(&c, product).as_deref(), Some("XIBERIA MG-10"));
            assert!(!can_query(&c, product));
        }
        for other in ["", "MG-100", "Bloody MR710", "Dark Project HS6 PRO", "Other MG-10", "XIBERIA X7 Mouse"] {
            assert!(name(&c, other).is_none());
        }
        c.usage_page = 0x000c;
        assert!(name(&c, "MG-10").is_none());
        c.usage_page = 0xff82;
        assert!(!can_query(&c, "XIBERIA K03S"));
    }

    #[test]
    fn only_documented_aliases_send_queries() {
        let shared = collection(0x10d6, 0x4801);
        for product in ["K02BS", "XIBERIA WG500S", "S21GS", "K01S"] {
            assert!(name(&shared, product).is_some());
            assert!(!can_query(&shared, product));
        }
        assert!(can_query(&shared, "XIBERIA K03S"));
        assert!(!can_query(&shared, "K03S"));
        assert!(can_query(&collection(0x36f9, 0xc009), "XIBERIA K03S"));
        assert!(can_query(&collection(0x36f9, 0xf039), "S21GS"));
        assert_eq!(name(&collection(0x36f9, 0xc001), "K05S").as_deref(), Some("XIBERIA K05S"));
        assert!(name(&collection(0x36f9, 0xaa20), "XIBERIA X7").is_none());
        assert!(name(&collection(0x1111, 0xf039), "S21GS").is_none());
    }

    #[test]
    fn reject_receiver_power_echo_and_disconnected_status() {
        let mut r = [0; 64];
        for prefix in [[0x55, 0x65, 0, 100], [0x55, 0x65, 1, 0], [0x55, 0x65, 73, 0x1a], [0x55, 0x65, 101, 2]] {
            r[..4].copy_from_slice(&prefix);
            assert_eq!(battery(&r), None);
        }
        r[..4].copy_from_slice(&[0x55, 0x65, 56, 2]);
        assert_eq!(battery(&r), Some((56, false, false)));
        assert_eq!(battery(&r[..4]), None);
        r[3] = 3;
        assert_eq!(battery(&r), Some((56, true, false)));
        r[..8].copy_from_slice(&[0x55, 0x10, 1, 0, 0, 0, 0, 0x80 | 74]);
        assert_eq!(status(&r), None);
        r[4] = 1;
        assert_eq!(status(&r), Some(74));
    }
}
