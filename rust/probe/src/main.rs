#![windows_subsystem = "windows"]
use std::{
    path::PathBuf,
    thread,
    time::{Duration, Instant},
};
use windows::{
    Win32::{
        Foundation::*,
        System::Com::*,
        UI::{Accessibility::*, Shell::*, WindowsAndMessaging::*},
    },
    core::*,
};

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetCurrentThreadId() -> u32;
    fn QueryPerformanceCounter(out: *mut i64) -> i32;
}
fn ticks() -> i64 {
    let mut n = 0;
    unsafe { QueryPerformanceCounter(&mut n) };
    n
}

mod events;
// The probe must leave all windows that predate the session untouched.
static EXISTING: std::sync::OnceLock<Vec<isize>> = std::sync::OnceLock::new();
static NOTIFIED: [AtomicI64; 2] = [AtomicI64::new(0), AtomicI64::new(0)];
use std::sync::atomic::{AtomicI64, AtomicIsize, AtomicU32, Ordering::SeqCst};
static MAIN: AtomicU32 = AtomicU32::new(0);
static REG: AtomicU32 = AtomicU32::new(0);
static TARGET: AtomicIsize = AtomicIsize::new(0);
static DIRECT: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);
static SOURCE: AtomicIsize = AtomicIsize::new(0);
static SKIP: AtomicIsize = AtomicIsize::new(0);
static START: AtomicI64 = AtomicI64::new(0);
static MASK: AtomicI64 = AtomicI64::new(0);
trait Shared<T> {
    fn get(&self) -> T;
    fn set(&self, v: T);
}
impl Shared<isize> for AtomicIsize {
    fn get(&self) -> isize {
        self.load(SeqCst)
    }
    fn set(&self, v: isize) {
        self.store(v, SeqCst)
    }
}
impl Shared<i64> for AtomicI64 {
    fn get(&self) -> i64 {
        self.load(SeqCst)
    }
    fn set(&self, v: i64) {
        self.store(v, SeqCst)
    }
}
const MARK: PCWSTR = w!("ETabProbe.Mask");
const OWNER: PCWSTR = w!("ETabProbe.Owner");
fn owned(h: HWND) -> bool {
    unsafe { GetPropW(h, OWNER).0 as usize == std::process::id() as usize }
}
// Keep hidden preloads out of the merge slot until their foreground/show event.
fn prepare(h: HWND) {
    unsafe {
        if h.0.is_null()
            || h.0 as isize == SKIP.get()
            || h.0 as isize == SOURCE.get()
            || IsWindowVisible(h).as_bool()
            || GetAncestor(h, GA_ROOT) != h
            || h.0 as isize == TARGET.get()
            || EXISTING.get().is_some_and(|v| v.contains(&(h.0 as isize)))
        {
            return;
        }
        let mut name = [0u16; 32];
        if GetClassNameW(h, &mut name) != 13
            || !name[..13]
                .iter()
                .copied()
                .eq("CabinetWClass".encode_utf16())
        {
            return;
        }
        let style = GetWindowLongW(h, GWL_EXSTYLE);
        if style & WS_EX_LAYERED.0 as i32 != 0
            || !GetPropW(h, OWNER).0.is_null()
            || !GetPropW(h, MARK).0.is_null()
        {
            return;
        }
        if SetPropW(h, OWNER, HANDLE(std::process::id() as usize as _)).is_err() {
            return;
        }
        SetWindowLongW(h, GWL_EXSTYLE, style | WS_EX_LAYERED.0 as i32);
        if SetLayeredWindowAttributes(h, COLORREF(0), 0, LWA_ALPHA).is_err() {
            SetWindowLongW(h, GWL_EXSTYLE, style);
            let _ = RemovePropW(h, OWNER);
        }
    }
}
fn restore(raw: isize, token: isize) {
    unsafe {
        let h = HWND(raw as _);
        if GetPropW(h, MARK).0 as isize != token {
            return;
        }
        let _ = RemovePropW(h, MARK);
        let _ = RemovePropW(h, OWNER);
        let _ = SetLayeredWindowAttributes(h, COLORREF(0), 255, LWA_ALPHA);
        SetWindowLongW(
            h,
            GWL_EXSTYLE,
            GetWindowLongW(h, GWL_EXSTYLE) & !(WS_EX_LAYERED.0 as i32),
        );
        let _ = ShowWindowAsync(h, SW_SHOWNOACTIVATE);
    }
}
unsafe extern "system" fn event(
    _: HWINEVENTHOOK,
    ev: u32,
    h: HWND,
    id: i32,
    _: i32,
    _: u32,
    _: u32,
) {
    unsafe {
        if id != 0 || ev == EVENT_OBJECT_DESTROY {
            return;
        }
        if ev == EVENT_OBJECT_CREATE {
            prepare(h);
            return;
        }
        if SOURCE.get() != 0 {
            // A second frame must remain usable while the merge slot is busy.
            if h.0 as isize != SOURCE.get()
                && matches!(ev, EVENT_SYSTEM_FOREGROUND | EVENT_OBJECT_SHOW)
                && owned(h)
                && GetPropW(h, MARK).0.is_null()
            {
                let _ = SetLayeredWindowAttributes(h, COLORREF(0), 255, LWA_ALPHA);
                SetWindowLongW(
                    h,
                    GWL_EXSTYLE,
                    GetWindowLongW(h, GWL_EXSTYLE) & !(WS_EX_LAYERED.0 as i32),
                );
                let _ = RemovePropW(h, OWNER);
                return;
            }
            // Explorer may replace the extended style when showing a preloaded frame.
            if h.0 as isize == SOURCE.get()
                && ev == EVENT_OBJECT_SHOW
                && GetPropW(h, MARK).0 as isize == START.get() as isize
                && START.get() != 0
            {
                let style = GetWindowLongW(h, GWL_EXSTYLE);
                if style & WS_EX_LAYERED.0 as i32 == 0 {
                    SetWindowLongW(h, GWL_EXSTYLE, style | WS_EX_LAYERED.0 as i32);
                }
                let _ = SetLayeredWindowAttributes(h, COLORREF(0), 0, LWA_ALPHA);
            }
            return;
        }
        // Background preloaded frames can live for seconds without being opened.
        if ev == EVENT_OBJECT_SHOW && !IsWindowVisible(h).as_bool() {
            return;
        }
        if GetAncestor(h, GA_ROOT) != h {
            return;
        }
        let raw = h.0 as isize;
        if EXISTING.get().is_some_and(|frames| frames.contains(&raw)) {
            return;
        }
        if id != 0
            || raw == 0
            || raw == TARGET.get()
            || SOURCE.get() != 0
            || !matches!(
                ev,
                EVENT_SYSTEM_FOREGROUND | EVENT_OBJECT_SHOW | EVENT_OBJECT_CREATE
            )
        {
            return;
        }
        let mut name = [0; 32];
        if GetClassNameW(h, &mut name) != 13
            || !name[..13]
                .iter()
                .copied()
                .eq("CabinetWClass".encode_utf16())
        {
            return;
        }
        let token = ticks();
        if SOURCE.compare_exchange(0, raw, SeqCst, SeqCst).is_err() {
            return;
        }
        START.set(token);
        MASK.set(0);
        let style = GetWindowLongW(h, GWL_EXSTYLE);
        if !GetPropW(h, MARK).0.is_null() || h.0 as isize == SKIP.get() {
            SOURCE.set(0);
            return;
        }
        let prepared = owned(h);
        if (prepared || style & WS_EX_LAYERED.0 as i32 == 0)
            && SetPropW(h, MARK, HANDLE(token as _)).is_ok()
        {
            if !prepared {
                let _ = SetPropW(h, OWNER, HANDLE(std::process::id() as usize as _));
                if !DIRECT.load(SeqCst) {
                    let _ = ShowWindowAsync(h, SW_HIDE);
                }
            }
            if style & WS_EX_LAYERED.0 as i32 == 0 {
                SetWindowLongW(h, GWL_EXSTYLE, style | WS_EX_LAYERED.0 as i32);
            }
            if SetLayeredWindowAttributes(h, COLORREF(0), 0, LWA_ALPHA).is_ok() {
                MASK.set(ticks());
            } else {
                let _ = ShowWindowAsync(h, SW_HIDE);
            }
            // Independent timeout even when a shell COM call blocks the STA.
            if thread::Builder::new()
                .spawn(move || {
                    for _ in 0..60 {
                        thread::sleep(Duration::from_millis(50));
                        if GetPropW(HWND(raw as _), MARK).0 as isize != token as isize {
                            return;
                        }
                    }
                    restore(raw, token as isize)
                })
                .is_err()
            {
                restore(raw, token as isize)
            }
        }
        let _ = PostThreadMessageW(MAIN.load(SeqCst), WM_APP, WPARAM(0), LPARAM(0));
    }
}
fn child(web: &IWebBrowser2) -> Option<isize> {
    unsafe {
        let sp: IServiceProvider = web.cast().ok()?;
        let browser: IShellBrowser = sp.QueryService(&IShellBrowser::IID).ok()?;
        Some(browser.GetWindow().ok()?.0 as isize)
    }
}
fn frames(shell: &IShellWindows) -> impl Iterator<Item = IWebBrowser2> + '_ {
    unsafe {
        (0..shell.Count().unwrap_or(0))
            .rev()
            .filter_map(|i| shell.Item(&VARIANT::from(i)).ok()?.cast().ok())
    }
}
fn tabs(frame: isize) -> Vec<isize> {
    unsafe {
        let mut v = vec![];
        let mut last = HWND::default();
        while let Ok(h) = FindWindowExW(HWND(frame as _), last, w!("ShellTabWindowClass"), None) {
            if h.0.is_null() || v.contains(&(h.0 as isize)) {
                break;
            }
            v.push(h.0 as isize);
            last = h;
        }
        v
    }
}
fn frame(w: &IWebBrowser2) -> isize {
    unsafe { w.HWND().map(|h| h.0).unwrap_or(0) }
}
fn url(w: &IWebBrowser2) -> Option<String> {
    unsafe { Some(w.LocationURL().ok()?.to_string()) }
}
struct Job {
    source_tab: isize,
    src: IWebBrowser2,
    path: String,
    old: Vec<isize>,
    dest: Option<IWebBrowser2>,
}
fn run() -> Result<()> {
    unsafe {
        let root = PathBuf::from(std::env::args_os().nth(1).expect("test directory"));
        let base = format!("file:///{}/", root.display().to_string().replace('\\', "/"));
        let shell: IShellWindows = CoCreateInstance(&ShellWindows, None, CLSCTX_ALL)?;
        let Some(anchor) =
            frames(&shell).find(|w| url(w).as_deref() == Some(&(base.clone() + "anchor")))
        else {
            return Ok(());
        };
        let target = frame(&anchor);

        if target == 0 {
            return Ok(());
        }
        TARGET.set(target);
        let _ = EXISTING.set(frames(&shell).map(|w| frame(&w)).collect());
        MAIN.store(GetCurrentThreadId(), SeqCst);
        let mut msg = MSG::default();
        let _ = PeekMessageW(&mut msg, None, 0, 0, PM_NOREMOVE);
        let mode = std::env::var("PROBE_MODE").unwrap_or_default();
        DIRECT.store(std::env::var("ETAB_DIRECT").as_deref() == Ok("1"), SeqCst);
        let _events = if mode != "thread" {
            Some(events::Subscription::new(&shell)?)
        } else {
            None
        };
        let (tx, rx) = std::sync::mpsc::sync_channel(1);
        thread::spawn(move || {
            let _ = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
            let hook = SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND,
                EVENT_SYSTEM_FOREGROUND,
                None,
                Some(event),
                0,
                0,
                WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS,
            );
            let show = SetWinEventHook(
                EVENT_OBJECT_SHOW,
                EVENT_OBJECT_SHOW,
                None,
                Some(event),
                0,
                0,
                WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS,
            );
            let mut create = HWINEVENTHOOK::default();
            if std::env::var("ETAB_RECOVERY").as_deref() == Ok("1") {
                create = SetWinEventHook(
                    EVENT_OBJECT_CREATE,
                    EVENT_OBJECT_CREATE,
                    None,
                    Some(event),
                    0,
                    0,
                    WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS,
                );
                let mut prev = HWND::default();
                for _ in 0..128 {
                    let Ok(h) = FindWindowExW(None, prev, w!("CabinetWClass"), None) else {
                        break;
                    };
                    if h.0.is_null() || h == prev {
                        break;
                    }
                    prepare(h);
                    prev = h;
                }
            }
            let _ = tx.send(!hook.0.is_null() && !show.0.is_null());
            if hook.0.is_null() {
                return;
            }
            let mut m = MSG::default();
            while GetMessageW(&mut m, None, 0, 0).0 > 0 {
                DispatchMessageW(&m);
            }
            let _ = UnhookWinEvent(hook);
            let _ = UnhookWinEvent(show);
            if !create.0.is_null() {
                let _ = UnhookWinEvent(create);
            }
            CoUninitialize();
        });
        if rx.recv() != Ok(true) {
            return Err(Error::from_win32());
        }
        let mut job: Option<Job> = None;
        // Only index tabs opened by this process. Always recheck live identifiers and URL.
        let mut known = std::collections::HashMap::<String, (isize, usize, IWebBrowser2)>::new();
        let mut opened = None;

        let mut timer = 0;
        let mut begin = Instant::now();
        let mut stamps = [0i64; 6];
        let mut locate = [0i64; 7];
        let mut subscription = None;
        std::fs::write(root.join("ready"), "ready").unwrap();
        while GetMessageW(&mut msg, None, 0, 0).0 > 0 {
            DispatchMessageW(&msg);
            if msg.message == WM_APP + 1 && SOURCE.get() == 0 {
                if let Some(src) = frames(&shell).find(|w| {
                    frame(w) != target
                        && url(w).is_some_and(|u| u.starts_with(&(base.clone() + "case-")))
                }) {
                    event(
                        HWINEVENTHOOK::default(),
                        EVENT_SYSTEM_FOREGROUND,
                        HWND(frame(&src) as _),
                        0,
                        0,
                        0,
                        0,
                    );
                }
            }
            let source = SOURCE.get();
            if source == 0 {
                continue;
            }
            if msg.message == WM_APP && timer == 0 {
                stamps = [START.get(), MASK.get(), 0, 0, 0, 0];
                locate = [0; 7];
                begin = Instant::now();
                timer = SetTimer(None, 0, 10, None);
                if timer == 0 {
                    SKIP.set(source);
                    restore(source, START.get() as isize);
                    SOURCE.set(0);
                    continue;
                }
            } else if (msg.message != WM_TIMER
                && msg.message != WM_APP + 1
                && msg.message != WM_APP + 2)
                || timer == 0
            {
                continue;
            }
            let mut closed = false;
            let work = || -> Result<bool> {
                if begin.elapsed() > Duration::from_millis(2700)
                    || !IsWindow(HWND(source as _)).as_bool()
                {
                    return Ok(true);
                }
                if job.is_none() {
                    if mode != "thread"
                        && REG.load(SeqCst) == 0
                        && begin.elapsed() < Duration::from_millis(420)
                    {
                        return Ok(false);
                    }
                    if locate[0] == 0 {
                        locate[0] = ticks()
                    }

                    let Some(src) = events::LATEST
                        .with(|c| c.take())
                        .filter(|w| frame(w) == source)
                        .or_else(|| frames(&shell).find(|w| frame(w) == source))
                    else {
                        return Ok(false);
                    };
                    if locate[1] == 0 {
                        locate[1] = ticks()
                    }
                    let Some(path) = events::PATH
                        .with(|p| p.take())
                        .filter(|(id, _)| *id == source)
                        .map(|(_, u)| u)
                        .or_else(|| url(&src))
                        .filter(|p| !p.is_empty())
                    else {
                        return Ok(false);
                    };
                    locate[2] = ticks();
                    let source_tabs = tabs(source);
                    if source_tabs.is_empty() {
                        return Ok(false);
                    }
                    if !path.starts_with(&(base.clone() + "case-"))
                        || source_tabs.len() != 1
                        || frame(&anchor) != target
                    {
                        return Ok(true);
                    }
                    let source_tab = source_tabs[0];
                    let old = {
                        let old = tabs(target);
                        if old.is_empty() {
                            return Ok(true);
                        }
                        stamps[2] = ticks();
                        if let Some((tab, index, dst)) = known.get(&path).cloned()
                            && old.contains(&tab)
                            && frame(&dst) == target
                            && url(&dst).as_ref() == Some(&path)
                            && child(&dst) == Some(tab)
                        {
                            if old.first() != Some(&tab) {
                                if index > 8 {
                                    return Ok(true);
                                }
                                PostMessageW(
                                    HWND(target as _),
                                    WM_COMMAND,
                                    WPARAM(0xA221),
                                    LPARAM(index as isize),
                                )?;
                            }
                            let _ = SetForegroundWindow(HWND(target as _));
                            events::NAV.set(0);
                            events::PENDING.with(|v| {
                                v.replace(Some(events::Check {
                                    src: src.clone(),
                                    dst: dst.clone(),
                                    anchor: anchor.clone(),
                                    path: path.clone(),
                                    anchor_url: base.clone() + "anchor",
                                    source,
                                    source_tab,
                                    target,
                                    started: begin,
                                    tab,
                                }))
                            });
                            job = Some(Job {
                                source_tab,
                                src,
                                path,
                                old,
                                dest: Some(dst),
                            });
                            return Ok(false);
                        }
                        PostMessageW(HWND(old[0] as _), WM_COMMAND, WPARAM(0xA21B), LPARAM(0))?;
                        old
                    };
                    job = Some(Job {
                        source_tab,
                        src,
                        path,
                        old,
                        dest: None,
                    });
                    return Ok(false);
                }
                let j = job.as_mut().unwrap();
                if j.dest.is_none() {
                    let current = tabs(target);
                    let mut fresh = current.iter().filter(|id| !j.old.contains(id));
                    let Some(&id) = fresh.next() else {
                        return Ok(false);
                    };
                    if fresh.next().is_some() {
                        return Ok(true);
                    }
                    if stamps[3] == 0 {
                        stamps[3] = ticks()
                    }
                    if mode != "thread"
                        && REG.load(SeqCst) < 2
                        && begin.elapsed() < Duration::from_millis(650)
                    {
                        return Ok(false);
                    }
                    if shell.Count()? < j.old.len() as i32 + 2 {
                        return Ok(false);
                    }
                    locate[3] = ticks();
                    let dst = if let Some((_, web, sub)) = events::NEW_TAB
                        .with(|v| v.take())
                        .filter(|(tab, _, _)| *tab == id)
                    {
                        subscription = Some(sub);
                        web
                    } else {
                        let Some(dst) = events::LATEST
                            .with(|c| c.take())
                            .filter(|w| child(w) == Some(id))
                            .or_else(|| frames(&shell).find(|w| child(w) == Some(id)))
                        else {
                            return Ok(false);
                        };
                        if frame(&dst) != target || url(&dst).is_none_or(|p| !p.is_empty()) {
                            return Ok(false);
                        }
                        dst
                    };
                    locate[4] = ticks();
                    let path = VARIANT::from(BSTR::from(
                        j.path
                            .trim_start_matches("file:///")
                            .replace('/', "\\")
                            .as_str(),
                    ));
                    let empty = VARIANT::default();
                    let a = Some(&empty as *const VARIANT);
                    events::NAV.set(0);
                    events::PENDING.with(|v| {
                        v.replace(Some(events::Check {
                            src: j.src.clone(),
                            dst: dst.clone(),
                            anchor: anchor.clone(),
                            path: j.path.clone(),
                            anchor_url: base.clone() + "anchor",
                            source,
                            source_tab: j.source_tab,
                            target,
                            started: begin,
                            tab: id,
                        }))
                    });
                    opened = Some((j.path.clone(), id, current.len(), dst.clone()));
                    // Navigate the verified new tab directly via the shell namespace.
                    let direct = || -> Result<()> {
                        let sp: IServiceProvider = dst.cast()?;
                        let browser: IShellBrowser = sp.QueryService(&IShellBrowser::IID)?;
                        if browser.GetWindow()?.0 as isize != id {
                            return Err(E_FAIL.into());
                        }
                        let name =
                            HSTRING::from(j.path.trim_start_matches("file:///").replace('/', "\\"));
                        let mut pidl = std::ptr::null_mut();
                        SHParseDisplayName(&name, None, &mut pidl, 0, None)?;
                        let result = browser.BrowseObject(pidl, SBSP_SAMEBROWSER | SBSP_ABSOLUTE);
                        CoTaskMemFree(Some(pidl.cast()));
                        result
                    };
                    if !DIRECT.load(SeqCst) {
                        dst.Navigate2(&path, a, a, a, a)?;
                    } else if direct().is_err() {
                        if child(&dst) != Some(id)
                            || frame(&dst) != target
                            || url(&dst).is_none_or(|s| !s.is_empty())
                        {
                            return Ok(true);
                        }
                        dst.Navigate2(&path, a, a, a, a)?;
                    }
                    stamps[4] = ticks();
                    j.dest = Some(dst);
                    return Ok(false);
                }
                // Only validate outside Explorer's COM event callback.
                if subscription.is_some() {
                    locate[5] = events::NAV.get();
                }
                events::verify_once();
                if let Some((ready, done)) = events::DONE.take() {
                    locate[5] = events::NAV.get();
                    locate[6] = ready;
                    stamps[5] = done;
                    closed = true;
                }
                Ok(closed)
            };
            let mut work = work;
            if work().unwrap_or(true) {
                events::PENDING.with(|v| v.take());
                events::DONE.set(None);
                if !closed {
                    SKIP.set(source);
                    restore(source, START.get() as isize)
                }
                if let Some((path, id, index, web)) = opened.take()
                    && closed
                {
                    let live = tabs(target);
                    known.retain(|_, (h, _, _)| live.contains(h));
                    if index <= 8 {
                        known.insert(path, (id, index, web));
                    }
                }
                let _ = KillTimer(None, timer);
                timer = 0;
                job = None;
                subscription = None;
                events::NEW_TAB.with(|v| v.take());
                events::PATH.with(|p| p.take());
                events::LATEST.with(|p| p.take());

                let _ = std::fs::write(
                    root.join("status"),
                    format!(
                        "{} {} {} {} {} {} {}",
                        stamps.map(|n| n.to_string()).join(" "),
                        REG.swap(0, SeqCst),
                        source,
                        NOTIFIED[0].swap(0, SeqCst),
                        NOTIFIED[1].swap(0, SeqCst),
                        locate.map(|n| n.to_string()).join(" "),
                        events::DETAIL
                            .each_ref()
                            .map(|n| n.swap(0, SeqCst).to_string())
                            .join(" ")
                    ),
                );
                SOURCE.set(0);
            }
        }
        Ok(())
    }
}
fn main() -> Result<()> {
    unsafe {
        let _ = SetProcessDPIAware();
        CoInitializeEx(None, COINIT_APARTMENTTHREADED).ok()?;
        let r = run();
        CoUninitialize();
        r
    }
}
