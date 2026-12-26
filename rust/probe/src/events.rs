use super::*;
use windows_implement::implement;

#[implement(DShellWindowsEvents, DWebBrowserEvents2)]
struct Sink(IShellWindows);
impl DWebBrowserEvents2_Impl for Sink_Impl {}
pub static NAV: AtomicI64 = AtomicI64::new(0);
pub static DETAIL: [AtomicI64; 4] = [const { AtomicI64::new(0) }; 4];
// Access only on the COM STA. Take the work item before any reentrant calls.
pub struct Check {
    pub src: IWebBrowser2,
    pub dst: IWebBrowser2,
    pub anchor: IWebBrowser2,
    pub path: String,
    pub anchor_url: String,
    pub source: isize,
    pub source_tab: isize,
    pub target: isize,
    pub started: Instant,
    pub tab: isize,
}
impl Check {
    pub fn verify(&self) -> Option<(i64, i64)> {
        unsafe {
            if tabs(self.target).first() != Some(&self.tab)
                || url(&self.dst).as_ref() != Some(&self.path)
                || self.dst.Busy().ok()?.as_bool()
            {
                return None;
            }
            let ready = ticks();
            if SOURCE.get() != self.source
                || TARGET.get() != self.target
                || !IsWindow(HWND(self.target as _)).as_bool()
            {
                return None;
            }
            DETAIL[0].set(ticks());
            if url(&self.src).as_ref() != Some(&self.path) {
                return None;
            }
            DETAIL[1].set(ticks());
            if tabs(self.source).as_slice() != [self.source_tab]
                || GetAncestor(HWND(self.source_tab as _), GA_ROOT) != HWND(self.source as _)
            {
                return None;
            }
            DETAIL[2].set(ticks());
            if url(&self.anchor).as_ref() != Some(&self.anchor_url) {
                return None;
            }
            DETAIL[3].set(ticks());
            if GetAncestor(HWND(self.tab as _), GA_ROOT) != HWND(self.target as _)
                || tabs(self.target).first() != Some(&self.tab)
                || self.started.elapsed() > Duration::from_millis(2700)
            {
                return None;
            }
            let done = ticks();
            PostMessageW(HWND(self.source as _), WM_CLOSE, WPARAM(0), LPARAM(0)).ok()?;
            Some((ready, done))
        }
    }
}
thread_local! {
    pub static PENDING:std::cell::RefCell<Option<Check>>=const{std::cell::RefCell::new(None)};
    pub static DONE:std::cell::Cell<Option<(i64,i64)>>=const{std::cell::Cell::new(None)};
}
pub fn verify_once() {
    if let Some(check) = PENDING.with(|v| v.take()) {
        if let Some(done) = check.verify() {
            DONE.set(Some(done))
        } else {
            PENDING.with(|v| v.replace(Some(check)));
        }
    }
}
thread_local! {pub static NEW_TAB:std::cell::RefCell<Option<(isize,IWebBrowser2,Subscription)>>=const{std::cell::RefCell::new(None)};}
thread_local! {

pub static PATH:std::cell::RefCell<Option<(isize,String)>>=const{std::cell::RefCell::new(None)};

}
thread_local! {pub static LATEST:std::cell::RefCell<Option<IWebBrowser2>>=const{std::cell::RefCell::new(None)};}
impl DShellWindowsEvents_Impl for Sink_Impl {}
#[allow(non_snake_case)]
impl IDispatch_Impl for Sink_Impl {
    fn GetTypeInfoCount(&self) -> Result<u32> {
        Ok(0)
    }
    fn GetTypeInfo(&self, _: u32, _: u32) -> Result<ITypeInfo> {
        Err(E_NOTIMPL.into())
    }
    fn GetIDsOfNames(
        &self,
        _: *const GUID,
        _: *const PCWSTR,
        _: u32,
        _: u32,
        _: *mut i32,
    ) -> Result<()> {
        Err(E_NOTIMPL.into())
    }
    fn Invoke(
        &self,
        id: i32,
        _: *const GUID,
        _: u32,
        _: DISPATCH_FLAGS,
        _: *const DISPPARAMS,
        _: *mut VARIANT,
        _: *mut EXCEPINFO,
        _: *mut u32,
    ) -> Result<()> {
        if id == 252 || id == 259 {
            NAV.set(ticks());
            unsafe {
                let _ = PostThreadMessageW(MAIN.load(SeqCst), WM_APP + 2, WPARAM(0), LPARAM(0));
            }
        }
        if id == 200 {
            let n = REG.fetch_add(1, SeqCst);
            if n < 2 {
                NOTIFIED[n as usize].set(ticks());
            }
            unsafe {
                if let Some(web) = frames(&self.0).next() {
                    let hwnd = frame(&web);
                    if let Some(u) = url(&web) {
                        if hwnd == SOURCE.get() && !u.is_empty() {
                            PATH.with(|p| p.replace(Some((hwnd, u))));
                        } else if hwnd == TARGET.get() && u.is_empty() && SOURCE.get() != 0 {
                            if let Some(id) = child(&web)
                                && let Ok(sub) = Subscription::browser(&web, &self.0)
                            {
                                NEW_TAB.with(|v| v.replace(Some((id, web.clone(), sub))));
                            }
                        }
                    }
                    LATEST.with(|cache| cache.replace(Some(web)));
                }
                let _ = PostThreadMessageW(MAIN.load(SeqCst), WM_APP + 1, WPARAM(0), LPARAM(0));
            }
        }
        Ok(())
    }
}
pub struct Subscription(IConnectionPoint, u32);
impl Subscription {
    fn browser(web: &IWebBrowser2, shell: &IShellWindows) -> Result<Self> {
        unsafe {
            let container: IConnectionPointContainer = web.cast()?;
            let point = container.FindConnectionPoint(&DWebBrowserEvents2::IID)?;
            let sink: DWebBrowserEvents2 = Sink(shell.clone()).into();
            let cookie = point.Advise(&sink)?;
            Ok(Self(point, cookie))
        }
    }
    pub fn new(shell: &IShellWindows) -> Result<Self> {
        unsafe {
            let container: IConnectionPointContainer = shell.cast()?;
            let point = container.FindConnectionPoint(&DShellWindowsEvents::IID)?;
            let sink: DShellWindowsEvents = Sink(shell.clone()).into();
            let id = point.Advise(&sink)?;
            Ok(Self(point, id))
        }
    }
}
impl Drop for Subscription {
    fn drop(&mut self) {
        unsafe {
            let _ = self.0.Unadvise(self.1);
        }
    }
}
