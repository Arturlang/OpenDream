// One exported proc for each BYOND 516.1674 Byondapi function that OpenDream's first shim did not have.
use meowtonin::{byond, byond_fn, ByondResult, ByondValue};
use std::ffi::CString;

fn last_error() -> String {
    let mut buf = vec![0u8; 256];
    let mut len = buf.len() as u32;
    let ok = unsafe { byond().Byond_LastError(buf.as_mut_ptr().cast(), &mut len) };
    let used = (len as usize).saturating_sub(1).min(buf.len() - 1);
    format!("{}:{}:{}", ok as u8, len, String::from_utf8_lossy(&buf[..used]))
}

/// world.maxx read through the world value a library makes itself (World, 0)
#[byond_fn]
fn t_worldmaxx() -> ByondResult<ByondValue> {
    ByondValue::world().read_var("maxx")
}

#[byond_fn]
fn t_equiv(a: ByondValue, b: ByondValue) -> f32 {
    unsafe { byond().ByondValue_Equiv(&a.0, &b.0) as u8 as f32 }
}

#[byond_fn]
fn t_istype(v: ByondValue, path: String) -> f32 {
    let c = CString::new(path).unwrap();
    unsafe { byond().ByondValue_IsType(&v.0, c.as_ptr()) as u8 as f32 }
}

#[byond_fn]
fn t_listlen(n: f32) -> ByondResult<ByondValue> {
    ByondValue::new_list_len(n as u32)
}

#[byond_fn]
fn t_dimlist(a: f32, b: f32) -> ByondValue {
    let sizes = [a as u32, b as u32];
    let mut raw = ByondValue::NULL.0;
    let ok = unsafe { byond().Byond_CreateDimensionalList(&mut raw, sizes.as_ptr(), 2) };
    if !ok {
        return ByondValue::NULL;
    }
    ByondValue(raw)
}

/// t_listremove(list, item, item, ...): the count removed
#[byond_fn(variadic)]
fn t_listremove(args: Vec<ByondValue>) -> f32 {
    let raw: Vec<_> = args[1..].iter().map(|v| v.0).collect();
    unsafe { byond().Byond_ListRemove(&args[0].0, raw.as_ptr(), raw.len() as u32) as f32 }
}

/// Byond_Return with no waiting proc: false, and the error it set
#[byond_fn]
fn t_return() -> String {
    let ok = unsafe { byond().Byond_Return(&ByondValue::NULL.0, &ByondValue::new_num(1.0).0) };
    format!("{}|{}", ok as u8, last_error())
}

/// Byond_SetLastError then Byond_LastError, with a big buffer and with one too small
#[byond_fn]
fn t_lasterror(text: String) -> String {
    let c = CString::new(text).unwrap();
    unsafe { byond().Byond_SetLastError(c.as_ptr()) };
    let full = last_error();
    let mut small = [0u8; 4];
    let mut len = small.len() as u32;
    let ok = unsafe { byond().Byond_LastError(small.as_mut_ptr().cast(), &mut len) };
    unsafe { byond().Byond_SetLastError(std::ptr::null()) };
    let cleared = last_error();
    format!("{}|{}:{}:{}|{}", full, ok as u8, len, String::from_utf8_lossy(&small[..3]), cleared)
}

// NSV-4: what byondapi-rs and auxmos do. A failed call gives "ERR:" and the last error.
fn or_err(r: ByondResult<ByondValue>) -> ByondValue {
    r.unwrap_or_else(|_| ByondValue::new_string(format!("ERR:{}", last_error())))
}

/// A global var read through the global value (World, 1), as byondapi-rs new_global_ref() and auxmos do
#[byond_fn]
fn t_globalread(name: String) -> ByondValue {
    or_err(ByondValue::global().read_var(name))
}

/// A global var write through (World, 1)
#[byond_fn]
fn t_globalwrite(name: String, value: ByondValue) -> ByondValue {
    let mut g = ByondValue(ByondValue::global().0);
    or_err(g.write_var(name, value).map(|_| ByondValue::new_num(1.0)))
}

/// v.name(a) through Byond_CallProcByStrId: list.Add as byondapi-rs push_list does
#[byond_fn]
fn t_call(v: ByondValue, name: String, a: ByondValue) -> ByondValue {
    or_err(v.call(name, [a]))
}

/// name(a) through Byond_CallGlobalProcByStrId
#[byond_fn]
fn t_callglobal(name: String, a: ByondValue) -> ByondValue {
    or_err(meowtonin::proc::call_global(name, [a]))
}

/// Byond_LocateIn(needle, list): locate(needle) in list (auxmos katmos: a turf in high_pressure_delta)
#[byond_fn]
fn t_locatein(needle: ByondValue, list: ByondValue) -> ByondValue {
    let mut out = ByondValue::NULL.0;
    if unsafe { byond().Byond_LocateIn(&needle.0, &list.0, &mut out) } {
        ByondValue(out)
    } else {
        ByondValue::new_string(format!("ERR:{}", last_error()))
    }
}

/// Byond_LocateIn(needle, null): locate(needle) (a ref text, a tag or a type in the world)
#[byond_fn]
fn t_locate(needle: ByondValue) -> ByondValue {
    let mut out = ByondValue::NULL.0;
    if unsafe { byond().Byond_LocateIn(&needle.0, std::ptr::null(), &mut out) } {
        ByondValue(out)
    } else {
        ByondValue::new_string(format!("ERR:{}", last_error()))
    }
}
