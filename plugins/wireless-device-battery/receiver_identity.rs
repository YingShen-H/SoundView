// SPDX-License-Identifier: GPL-3.0-or-later
//! 补充 BatteryHub 原生驱动未返回电量的接收器；按 Windows 物理容器去重。
use crate::device::{DeviceKind, DeviceStatus, PollContext};
use crate::hid::{self, HidColl};
use super::xiberia_actions;

const XINPUT: (u16, u16) = (0x045e, 0x028e);

// 游戏控制器、厂商命令集合与接收器型号需同时匹配；排除散热器和音量按键。
fn candidate(c: &HidColl) -> bool {
    match (c.vid, c.pid) {
        (0x36f9, _) | (0x10d6, 0x4801) => matches!(c.page(), 0xff90 | 0xff00) && c.usage() == 1,
        (0x04b4 | 0x04b5, 0x2410..=0x2415) => (c.page(), c.usage()) == (0xffa0, 1),
        (0x37d7, 0x1002) => false,
        XINPUT | (0x37d7, _) => (c.page() == 1 && matches!(c.usage(), 4 | 5))
            || (c.page() == 0xffa0 && c.usage() <= 1),
        _ => false,
    }
}

fn pad_name(product: &str) -> Option<&str> {
    let name = product.trim();
    let name = name.strip_prefix("Controller (").and_then(|s| s.strip_suffix(')')).unwrap_or(name).trim();
    let lower = name.to_ascii_lowercase();
    let model = ["flydigi", "flydugi", "飞智"].iter().find_map(|prefix| lower.strip_prefix(prefix))?
        .trim_start_matches([' ', '-', '_']);
    let pad = ["2.4g", "2.4 g", "gamepad", "controller", "wireless controller", "wireless gamepad",
        "apex", "vader", "direwolf", "八爪鱼", "黑武士", "冰原狼", "手柄"];
    let other = ["bs2", "cooler", "散热", "mouse", "keyboard", "dock", "鼠标", "键盘", "耳机"];
    (pad.iter().any(|s| model.starts_with(s)) && !other.iter().any(|s| model.contains(s))).then_some(name)
}

pub fn poll(ctx: &mut PollContext) {
    poll_with(ctx, hid::product_string, |c, product| match c.vid {
        0x04b4 | 0x04b5 => super::flydigi_v1::read(c, product),
        0x36f9 | 0x10d6 => xiberia_actions::read(c, product),
        _ => None,
    });
}

fn poll_with(
    ctx: &mut PollContext,
    product: impl Fn(&HidColl) -> String,
    query: impl Fn(&HidColl, &str) -> Option<DeviceStatus>,
) {
    // 原生 HID、空间站、蓝牙、XInput 先读。无法归属到具体接收器的读数不得按型号复制。
    let products: std::collections::BTreeSet<_> = ctx.colls.iter().filter(|c| candidate(c))
        .map(|c| (c.vid, c.pid)).collect();
    for (vid, pid) in products {
        let headset = matches!(vid, 0x36f9 | 0x10d6);
        let kind = if headset { DeviceKind::Headset } else { DeviceKind::Gamepad };
        if ctx.is_claimed(vid, pid) {
            // C001 的原生驱动固定写 K03S；只在设备唯一时用真实产品名纠正，不改读数和键。
            if (vid, pid) == (0x36f9, 0xc001) {
                let colls = ctx.find(vid, pid, candidate);
                if let [c] = colls.as_slice()
                    && let Some(name) = xiberia_actions::name(c, &product(c))
                    && let Some(s) = ctx.out.iter_mut().find(|s| s.key == "xiberia:c001")
                {
                    s.name = name;
                }
            }
            // 飞智 V2 查询静默时上游仍提供原生键，保留接收器身份，电量仍为未知。
            if vid == 0x37d7 && super::flydigi::supports(vid, pid)
                && let Some(s) = ctx.out.iter_mut().find(|s| s.hw == Some((vid, pid)) && s.kind == kind
                    && s.key.starts_with("flydigi:") && !s.connected && s.percent < 0)
            {
                s.connected = true;
                s.via = "2.4 GHz 接收器".into();
            }
            continue;
        }
        if ctx.out.iter().any(|s| s.kind == kind && s.xinput_product == Some((vid, pid))) {
            continue;
        }
        let key = if headset { "xiberia:receiver" } else { "flydigi:receiver" };
        let bluetooth = ctx.bt_containers.clone();
        let first = ctx.out.len();
        ctx.poll_receivers(vid, pid, key, candidate, |c| {
            if !bluetooth.is_empty() && super::sdi::container_of_interface(&c.path).is_some_and(|id| bluetooth.contains(&id)) {
                return None;
            }
            let raw = product(c);
            let name = if headset { xiberia_actions::name(c, &raw)? } else { pad_name(&raw)?.into() };
            let mut status = query(c, &raw).unwrap_or_else(|| DeviceStatus {
                via: if headset || raw.contains("2.4") { "2.4 GHz 接收器" } else { "USB HID" }.into(),
                ..Default::default()
            });
            if status.name.is_empty() { status.name = name; }
            status.kind = kind;
            status.hw = Some((vid, pid));
            Some(status)
        });
        // 有读数时这五款使用 BatteryHub 的旧键。静默时不要创建第二张卡或断开布局绑定。
        if vid == 0x36f9 && matches!(pid, 0xf001 | 0xf002 | 0xf008 | 0xf016 | 0xc001)
            && let [s] = &mut ctx.out[first..]
            && s.receiver.as_ref().is_some_and(|r| r.only_receiver)
        {
            s.key = format!("xiberia:{pid:04x}");
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn pad(path: &str) -> HidColl {
        HidColl { path: path.into(), vid: 0x045e, pid: 0x028e, usage_page: 1, usage_id: 5, input_len: 15, ..Default::default() }
    }

    fn headset(path: &str) -> HidColl {
        HidColl { path: path.into(), vid: 0x10d6, pid: 0x4801, usage_page: 0xff90, usage_id: 1,
            input_len: 64, output_len: 64, ..Default::default() }
    }

    fn product(c: &HidColl) -> String {
        if c.vid == 0x045e { "Controller (Flydigi 2.4G Android)" } else { "MG-10" }.into()
    }

    #[test]
    fn shared_ids_without_battery_keep_one_card_per_receiver() {
        let mut ctx = PollContext { colls: vec![pad("pad"),headset("audio"),
            HidColl { usage_page: 0xff82, ..headset("other") },
            HidColl { usage_page: 0x0c, ..headset("keys") },
            HidColl { usage_page: 0x0b, ..headset("telephone") }], ..Default::default() };
        poll_with(&mut ctx, product, |_,_| None);
        assert_eq!(ctx.out.len(), 2);
        for (kind,name) in [(DeviceKind::Gamepad,"Flydigi 2.4G Android"),(DeviceKind::Headset,"XIBERIA MG-10")] {
            let s = ctx.out.iter().find(|s| s.kind == kind).unwrap();
            assert_eq!(s.name, name);
            assert!(s.connected && !s.asleep && !s.charging && !s.full);
            assert_eq!((s.percent, s.measured_at), (-1,None));
            assert!(!crate::settings::is_low(s,20));
            assert!(!s.key.is_empty());
        }
    }

    #[test]
    fn shared_vid_or_pid_alone_does_not_identify_a_brand() {
        for name in ["Xbox 360 Controller", "Controller (Xbox)", "Flydigi BS2 Pro", "Dark Project HS6 PRO", ""] {
            let mut ctx = PollContext { colls:vec![pad("one"),headset("two")], ..Default::default() };
            poll_with(&mut ctx, |_|name.into(), |_,_| panic!("不应查询其它设备"));
            assert!(ctx.out.is_empty());
        }
        let mut ctx = PollContext { colls:vec![HidColl {vid:0x37d7,pid:0x1002,usage_page:0xffa0,usage_id:0xff,..pad("bs2")}], ..Default::default() };
        poll_with(&mut ctx, |_|"FlyDigi BS2PRO".into(), |_,_| panic!("不应查询散热器"));
        assert!(ctx.out.is_empty());
    }

    #[test]
    fn only_the_same_physical_receiver_gets_a_new_measurement() {
        let mut ctx = PollContext { colls:vec![headset("one"),headset("two")], ..Default::default() };
        poll_with(&mut ctx, product, |_,_| None);
        assert_eq!(ctx.out.len(),2);
        let expected = ctx.out[0].key.clone();
        assert_ne!(expected,ctx.out[1].key);
        ctx.out.clear();
        ctx.claimed.clear();
        ctx.colls.reverse();
        poll_with(&mut ctx, product, |c,_| (c.path=="one").then(|| DeviceStatus { percent:63, ..Default::default() }));
        assert_eq!(ctx.out.len(),2);
        let first=ctx.out.iter().find(|s|s.key==expected).unwrap();
        assert_eq!(first.percent,63);
        assert!(first.measured_at.is_some());
        assert_eq!(ctx.out.iter().filter(|s|s.percent<0).count(),1);
    }

    #[test]
    fn compact_and_localized_controller_names_still_need_a_pad_signature() {
        for name in ["Flydugi2.4GAndroid", "Flydigi2.4GAndroid", "Flydigi-VADER 4 PRO", "飞智八爪鱼3", "Flydigi Wireless Gamepad"] {
            assert_eq!(pad_name(name), Some(name));
        }
        for name in ["Flydigicam 2.4G", "Flydigi-2.4G Mouse", "Flydigi BS2 Pro", "2.4G Android"] {
            assert_eq!(pad_name(name), None);
        }
    }

    #[test]
    fn a_shared_c001_keeps_its_real_name_along_with_the_upstream_reading() {
        let c = HidColl { vid: 0x36f9, pid: 0xc001, ..headset("one") };
        let mut ctx = PollContext { colls: vec![c], ..Default::default() };
        ctx.add(DeviceStatus {
            key: "xiberia:c001".into(), name: "XIBERIA K03S".into(), hw: Some((0x36f9, 0xc001)),
            kind: DeviceKind::Headset, percent: 59, ..Default::default()
        }, 0x36f9, 0xc001);
        poll_with(&mut ctx, |_| "K05S".into(), |_, _| panic!("不应重复查询"));
        assert_eq!(ctx.out.len(), 1);
        assert_eq!(ctx.out[0].name, "XIBERIA K05S");
        assert_eq!(ctx.out[0].key, "xiberia:c001");
        assert_eq!(ctx.out[0].percent, 59);
    }

    #[test]
    fn native_receiver_keeps_its_key_when_the_next_read_is_silent() {
        let c = HidColl { vid: 0x36f9, pid: 0xc001, ..headset("one") };
        let mut ctx = PollContext { colls: vec![c], ..Default::default() };
        poll_with(&mut ctx, |_| "K05S".into(), |_, _| None);
        assert_eq!(ctx.out[0].key, "xiberia:c001");
        assert_eq!(ctx.out[0].percent, -1);
        assert!(ctx.out[0].receiver.is_some());

        let pad = HidColl { vid: 0x37d7, pid: 0x2502, usage_page: 0xffa0, usage_id: 1, ..pad("pad") };
        let mut ctx = PollContext { colls: vec![pad], ..Default::default() };
        ctx.add(DeviceStatus {
            key: "flydigi:2502".into(), name: "Flydigi Apex 6".into(), kind: DeviceKind::Gamepad,
            hw: Some((0x37d7, 0x2502)), connected: false, ..Default::default()
        }, 0x37d7, 0x2502);
        poll_with(&mut ctx, |_| "Flydigi Apex 6".into(), |_, _| panic!("不应重复查询"));
        assert_eq!(ctx.out.len(), 1);
        assert_eq!(ctx.out[0].key, "flydigi:2502");
        assert!(ctx.out[0].connected && ctx.out[0].percent == -1);
    }

    #[test]
    fn existing_station_data_takes_priority_over_fallback() {
        let mut ctx = PollContext { colls:vec![pad("one")], ..Default::default() };
        ctx.add(DeviceStatus { key:"flydigi:station:unit".into(), hw:Some((0x045e,0x028e)), percent:80,
            kind:DeviceKind::Gamepad, ..Default::default() },0x045e,0x028e);
        poll_with(&mut ctx, product, |_,_|panic!("不应重复查询"));
        assert_eq!(ctx.out.len(),1);
        assert_eq!(ctx.out[0].percent,80);
        assert_eq!(ctx.out[0].key,"flydigi:station:unit");
    }
}
