//! Windows x64 only. WPF owns one SafeHandle per immutable scan. A callback
//! borrows its buffer only for the duration of a call and never takes ownership.
mod clean;
mod query;
mod search;
mod volume;
use std::sync::atomic::{AtomicBool, Ordering};
mod identity;
mod index;
mod inventory;
mod patterns;
mod related;
mod removal;
mod report;
mod review;
mod rules;
use index::Index;
use std::panic::catch_unwind;

type Emit = extern "system" fn(*const u8, i32) -> i32;
type Tick = extern "system" fn(i32) -> i32;
struct Batch(Vec<u8>, Emit);
impl Batch {
    fn number(&mut self, n: usize) {
        self.0.extend_from_slice(&(n as u32).to_le_bytes())
    }
    fn long(&mut self, n: u64) {
        self.0.extend_from_slice(&n.to_le_bytes())
    }
    fn text(&mut self, s: &str) {
        self.number(s.len());
        self.0.extend_from_slice(s.as_bytes())
    }
    fn send(&mut self) -> Option<()> {
        if self.0.len() > i32::MAX as usize || (self.1)(self.0.as_ptr(), self.0.len() as i32) == 0 {
            return None;
        }
        self.0.clear();
        Some(())
    }
    fn maybe(&mut self) -> Option<()> {
        if self.0.len() > 256 * 1024 {
            self.send()
        } else {
            Some(())
        }
    }
}
fn publish(idx: &Index, emit: Emit) -> Option<()> {
    let mut b = Batch(Vec::with_capacity(270000), emit);
    b.number(1);
    b.number(idx.dirs.len());
    b.number(idx.files.len());
    let mut pages = vec![0; idx.dirs.len()];
    for &i in &idx.personal {
        pages[i] = 4;
    }
    let local = index::env_path("LOCALAPPDATA");
    let programs = index::join(&local, "programs");
    for &i in &idx.data {
        if idx.dirs[i].lower != programs {
            pages[i] = 2;
        }
    }
    // All entries share one parent-first tree, including locked files.
    let mut totals = vec![(0usize, 0usize); idx.dirs.len()];
    for f in &idx.files {
        totals[f.dir].0 += 1;
    }
    for i in (1..idx.dirs.len()).rev() {
        let (files, dirs) = totals[i];
        let parent = idx.dirs[i].parent;
        totals[parent].0 += files;
        totals[parent].1 += dirs + 1;
    }
    for (i, d) in idx.dirs.iter().enumerate() {
        b.number(2);
        b.text(&d.path);
        b.long(d.bytes);
        b.number(d.system as usize);
        b.number(d.parent);
        b.number(totals[i].0);
        b.number(totals[i].1);
        b.long(d.modified);
        b.number(if d.bytes > 0 { pages[i] } else { 0 });
        b.maybe()?;
    }
    for (id, name, older) in rules::edge_versions(idx, &local) {
        b.number(11);
        b.number(id);
        b.text(name);
        b.number(older as usize);
    }
    let mut sent = vec![false; idx.files.len()];
    for (j, f) in idx.files.iter().enumerate() {
        b.number(3);
        b.number(f.dir);
        let key = idx.catalog.keys[j] as usize;
        b.number(key);
        if !sent[key] {
            b.text(&f.name);
            sent[key] = true;
        }
        b.long(f.bytes);
        b.long(f.created);
        b.long(f.modified);
        b.number(f.flags as usize);
        b.number(idx.allowed.get(j).copied().unwrap_or(0) as usize);
        b.number(idx.protected(j) as usize);
        b.number((f.bytes >= 100 * 1024 * 1024) as usize);
        b.maybe()?;
    }
    for (path, reason) in &idx.skipped {
        b.number(4);
        b.text(path);
        b.text(reason);
        b.maybe()?;
    }
    for &id in &idx.busy {
        b.number(13);
        b.number(id);
        b.maybe()?;
    }
    for &id in &idx.denied {
        b.number(12);
        b.number(id);
        b.maybe()?;
    }
    for g in &idx.groups {
        b.number(5);
        b.number(g.dir);
        b.text(&g.owner);
        b.text(g.kind);
        b.text(&g.keywords);
        b.number(g.protected as usize);
        b.number(g.temp as usize);
        b.number(g.files.len());
        for &f in &g.files {
            b.number(f)
        }
        b.maybe()?;
    }
    for row in &idx.cache_report {
        b.number(14);
        b.number(row.dir);
        b.text(&row.owner);
        b.text(row.category);
        b.text(row.reason);
        b.number(row.files.len());
        for &id in &row.files {
            b.number(id);
        }
        b.maybe()?;
    }
    for a in &idx.apps {
        b.number(6);
        b.text(&a.name);
        b.text(&a.path);
        b.text(a.kind);
        b.text(&a.icon);
        b.long(a.bytes);
        b.text(&a.id);
        b.number(a.registry as usize);
        b.text(&a.details.key);
        b.text(&a.details.description);
        b.text(&a.details.file);
        b.text(&a.details.args);
        b.number(a.details.keep as usize);
        b.number(a.store_ready as usize);
        // App flags: bit 0 = review only, bit 1 = registry size estimate.
        b.number(a.review as usize | ((a.estimated as usize) << 1));
        b.maybe()?
    }
    {
        related::review(idx, &mut b)?;
        let guards = [
            (
                index::join(&index::env_path("WINDIR"), "Installer"),
                "系统安装维护文件",
                "系统保护目录",
                "用于软件修复、更新与卸载，禁止清理。",
            ),
            (
                index::env_path("APPDATA"),
                "当前用户的应用数据",
                "用户数据保护",
                "建议保留账号、聊天记录和设置。只清理单独列出的缓存。",
            ),
            (
                index::env_path("ProgramData"),
                "共享应用数据",
                "共享目录保护",
                "建议保留。多个软件共用此目录，不能整目录清理。",
            ),
        ];
        for (path, name, kind, note) in guards {
            if !path.starts_with("c:\\") || !std::path::Path::new(&path).is_dir() {
                continue;
            }
            let actual = idx.dirs.iter().find(|d| d.lower == path).map_or_else(
                || {
                    std::fs::canonicalize(&path)
                        .ok()
                        .and_then(|p| {
                            p.to_str()
                                .map(|s| s.trim_start_matches(r"\\?\").to_string())
                        })
                        .unwrap_or(path.clone())
                },
                |d| d.path.clone(),
            );
            b.number(10);
            b.text(&actual);
            b.text(name);
            b.text(kind);
            b.text(note);
        }
    }
    b.number(7);
    b.long((idx.elapsed * 1000.) as u64);
    b.text(&idx.method);
    b.send()
}

// SAFETY: all exported handles are obtained from cc_scan and kept alive by
// SafeHandle. Native unwinding cannot cross the managed callback boundary.
#[unsafe(no_mangle)]
unsafe extern "system" fn cc_scan(tick: Tick, emit: Emit) -> *mut Index {
    catch_unwind(|| {
        let mut idx = Index::scan(|n| tick(n as i32) != 0)?;
        if tick(idx.files.len() as i32) == 0 {
            return None;
        }
        publish(&idx, emit)?;
        idx.cache_report = Vec::new();
        for g in &mut idx.groups {
            g.files = vec![];
        }

        idx.skipped = vec![];
        Some(Box::into_raw(Box::new(idx)))
    })
    .ok()
    .flatten()
    .unwrap_or(std::ptr::null_mut())
}
#[unsafe(no_mangle)]
unsafe extern "system" fn cc_free(ptr: *mut Index) {
    if !ptr.is_null() {
        unsafe { drop(Box::from_raw(ptr)) }
    }
}
#[unsafe(no_mangle)]
unsafe extern "system" fn cc_remove(ptr: *const Index, file: u32, level: u8) -> i32 {
    catch_unwind(|| clean::remove(unsafe { &*ptr }, file as usize, level)).unwrap_or(1)
}
#[unsafe(no_mangle)]
extern "system" fn cc_new_cancel() -> *mut AtomicBool {
    Box::into_raw(Box::new(AtomicBool::new(false)))
}
#[unsafe(no_mangle)]
unsafe extern "system" fn cc_cancel(cancel: *const AtomicBool) {
    unsafe { &*cancel }.store(true, Ordering::Relaxed)
}
#[unsafe(no_mangle)]
unsafe extern "system" fn cc_free_cancel(cancel: *mut AtomicBool) {
    unsafe { drop(Box::from_raw(cancel)) }
}
#[unsafe(no_mangle)]
unsafe extern "system" fn cc_visit(ptr: *const Index, id: u32) {
    let _ = catch_unwind(|| unsafe { &*ptr }.catalog.visit(id));
}

unsafe fn wide(ptr: *const u16, len: usize) -> String {
    if len == 0 {
        return String::new();
    }
    String::from_utf16_lossy(unsafe { std::slice::from_raw_parts(ptr, len) })
}
fn return_ids(ids: Option<Vec<u32>>, output: *mut u32, limit: usize) -> i32 {
    let Some(ids) = ids else { return -1 };
    if ids.len() > limit || ids.len() > i32::MAX as usize {
        return -1;
    }
    if !ids.is_empty() {
        unsafe { std::ptr::copy_nonoverlapping(ids.as_ptr(), output, ids.len()) }
    }
    ids.len() as i32
}
#[unsafe(no_mangle)]
unsafe extern "system" fn cc_filter(
    text: *const u16,
    len: u32,
    data: *const u16,
    chars: u32,
    count: u32,
    out: *mut u32,
) -> i32 {
    catch_unwind(|| {
        let (q, rows) = unsafe { (wide(text, len as usize), wide(data, chars as usize)) };
        return_ids(search::rows(&q, &rows, count as usize), out, count as usize)
    })
    .unwrap_or(-1)
}
#[unsafe(no_mangle)]
unsafe extern "system" fn cc_find(
    ptr: *const Index,
    dir: usize,
    text: *const u16,
    len: usize,
    sort: i32,
    similar: i32,
    out: *mut u32,
    cap: usize,
    cancel: *const AtomicBool,
) -> i32 {
    catch_unwind(|| {
        let (s, q, flag) = unsafe { (&*ptr, wide(text, len), &*cancel) };
        return_ids(s.search(dir, &q, sort, similar != 0, flag), out, cap)
    })
    .unwrap_or(-1)
}
#[unsafe(no_mangle)]
unsafe extern "system" fn cc_children(ptr: *const Index, dir: usize, mode: i32, emit: Emit) -> i32 {
    catch_unwind(|| {
        let s = unsafe { &*ptr };
        let d = &s.dirs[dir];
        let mut b = Batch(vec![], emit);
        match mode {
            0 => {
                for &id in &d.children {
                    b.number(id)
                }
            }
            1 => {
                for id in s.direct_files(dir) {
                    b.number(id)
                }
            }
            _ => {
                for id in s.descendants(dir) {
                    b.number(id)
                }
            }
        }
        b.send().is_some() as i32
    })
    .unwrap_or(0)
}

#[unsafe(no_mangle)]
unsafe extern "system" fn cc_related(
    ptr: *const Index,
    text: *const u16,
    len: usize,
    emit: Emit,
) -> i32 {
    catch_unwind(|| {
        let fields = String::from_utf16_lossy(unsafe { std::slice::from_raw_parts(text, len) });
        related::related(unsafe { &*ptr }, &fields, &mut Batch(vec![], emit)).is_some() as i32
    })
    .unwrap_or(0)
}
#[unsafe(no_mangle)]
unsafe extern "system" fn cc_present(registry: u32, text: *const u16, len: usize) -> i32 {
    catch_unwind(|| {
        let fields = String::from_utf16_lossy(unsafe { std::slice::from_raw_parts(text, len) });
        let (id, name) = fields.split_once('\0')?;
        removal::present(registry, id, name).map(i32::from)
    })
    .ok()
    .flatten()
    .unwrap_or(-1)
}
#[unsafe(no_mangle)]
unsafe extern "system" fn cc_uninstall(ptr: *const Index, id: u32, emit: Emit) -> i32 {
    catch_unwind(|| {
        let idx = unsafe { &*ptr };
        let Some(app) = idx.apps.get(id as usize) else {
            return 0;
        };
        let mut b = Batch(vec![], emit);
        match removal::uninstall(app) {
            Ok(code) => {
                b.number(code as usize);
                b.text("");
            }
            Err(error) => {
                b.number(0);
                b.text(&error);
            }
        }
        b.send().is_some() as i32
    })
    .unwrap_or(0)
}
