use rayon::prelude::*;
use std::sync::LazyLock;
use std::{fs, os::windows::fs::MetadataExt, time::Instant};
static SYSTEM_PACKAGE: LazyLock<regex::Regex> = LazyLock::new(|| {
    regex::Regex::new(r"(?i)^(?:MicrosoftWindows\.|MicrosoftCorporationII\.WinAppRuntime|Microsoft\.(?:WinAppRuntime|LanguageExperience|Ink\.|WidgetsPlatform|ApplicationCompatibility|AsyncText|Winget\.Source)|Microsoft\.Windows|Windows\.|Microsoft\.SecHealthUI|Microsoft\.AAD\.|Microsoft\.LockApp|Microsoft\.Win32WebViewHost|Microsoft\.UI\.Xaml|Microsoft\.VCLibs|Microsoft\.NET\.Native|Microsoft\.DesktopAppInstaller|cr\.sb\.)|_cw5n1h2txyewy$").unwrap()
});
static BOOT_FILE: LazyLock<regex::Regex> = LazyLock::new(|| {
    regex::Regex::new(r"(?i)^(?:pagefile\.sys|hiberfil\.sys|swapfile\.sys|bootmgr|bootnxt|dumpstack\.log(?:\.tmp)?|ntldr|boot\.ini|msdos\.sys|io\.sys|bootsect\.bak)$").unwrap()
});
use crate::{inventory, rules};

#[derive(Clone)]
pub struct Dir {
    pub path: String,
    pub modified: u64,
    pub reference: u64,
    pub lower: String,
    pub parent: usize,
    pub bytes: u64,
    pub children: Vec<usize>,
    pub range: std::ops::Range<usize>,
    pub system: bool,
    pub boundary: bool,
}
impl Dir {
    pub fn new(path: String, parent: usize, system: bool) -> Self {
        Self {
            lower: path.to_lowercase(),
            modified: 0,
            reference: 0,
            path,
            parent,
            system,
            boundary: false,
            bytes: 0,
            children: vec![],
            range: 0..0,
        }
    }
    pub fn leaf(&self) -> &str {
        self.path.rsplit('\\').next().unwrap_or_default()
    }
}
#[derive(Clone, Debug)]
pub struct File {
    pub name: std::sync::Arc<str>,
    pub dir: usize,
    pub bytes: u64,
    pub created: u64,
    pub modified: u64,
    pub flags: u32,
}
impl File {
    #[cfg(test)]
    pub fn read(name: String, dir: usize, m: &fs::Metadata) -> Self {
        Self {
            name: name.into(),
            dir,
            bytes: m.file_size(),
            created: m.creation_time(),
            modified: m.last_write_time(),
            flags: m.file_attributes(),
        }
    }
}
#[derive(Default)]
pub struct Index {
    pub dirs: Vec<Dir>,
    pub files: Vec<File>,
    pub order: Vec<usize>,
    pub catalog: crate::search::Catalog,
    pub method: String,
    pub skipped: Vec<(String, String)>,
    pub groups: Vec<rules::Group>,
    pub cache_report: Vec<rules::cache::Match>,
    pub apps: Vec<inventory::App>,
    pub data: Vec<usize>,
    pub personal: Vec<usize>,
    pub elapsed: f64,
    pub allowed: Vec<u8>,
    pub denied: Vec<usize>,
    pub busy: Vec<usize>,
    pub app_core: Vec<bool>,
    pub review_system: std::collections::HashSet<usize>,
    pub old_edge: std::collections::HashMap<usize, usize>,
}
#[derive(Default)]
pub(crate) struct Listing {
    pub record: Option<Vec<u8>>,
    folders: Vec<(String, u64, u64, bool)>,
    pub files: Vec<File>,
    pub issues: Vec<(String, String)>,
}
impl Listing {
    pub fn add(
        &mut self,
        dir: &Dir,
        id: usize,
        name: &str,
        flags: u32,
        value: u64,
        (created, modified): (u64, u64),
    ) {
        if flags & 0x1400 != 0 {
            self.issues
                .push((join(&dir.path, name), "链接或离线文件".into()));
        }
        if flags & 16 != 0 {
            self.folders
                .push((name.into(), value, modified, flags & 0x80001400 != 0));
        } else {
            let file = File {
                name: name.into(),
                dir: id,
                bytes: value,
                created,
                modified,
                flags,
            };
            self.files.push(file);
        }
        if let Some(raw) = self.record.as_mut() {
            crate::volume::append(raw, name, flags, value, created, modified);
        }
    }
}
pub(crate) fn read(dir: &Dir, id: usize, cache: bool) -> Listing {
    let mut list = Listing {
        record: cache.then(Vec::new),
        ..Default::default()
    };
    let entries = match fs::read_dir(&dir.path) {
        Ok(v) => v,
        Err(e) => {
            list.issues.push((dir.path.clone(), e.to_string()));
            return list;
        }
    };
    for entry in entries {
        let entry = match entry {
            Ok(v) => v,
            Err(e) => {
                list.issues.push((dir.path.clone(), e.to_string()));
                continue;
            }
        };
        let Ok(name) = entry.file_name().into_string() else {
            list.issues.push((
                entry.path().display().to_string(),
                "名称包含无法解码的字符，仅显示近似名称".into(),
            ));
            let label = entry.file_name().to_string_lossy().into_owned();
            list.add(dir, id, &label, 0x80000000, 0, (0, 0));
            continue;
        };
        let m = match entry.metadata() {
            Ok(m) => m,
            Err(e) => {
                list.issues
                    .push((entry.path().display().to_string(), e.to_string()));
                let directory = entry.file_type().is_ok_and(|t| t.is_dir());
                list.add(
                    dir,
                    id,
                    &name,
                    if directory { 0x80000010 } else { 0x80000000 },
                    0,
                    (0, 0),
                );
                continue;
            }
        };
        let flags = m.file_attributes();
        let value = if m.is_dir() {
            if cache && flags & 0x1400 == 0 {
                crate::volume::identity(&entry.path()).map_or(0, |p| p.0)
            } else {
                0
            }
        } else {
            m.file_size()
        };
        list.add(
            dir,
            id,
            &name,
            flags,
            value,
            (m.creation_time(), m.last_write_time()),
        );
    }
    list
}
pub fn join(parent: &str, leaf: &str) -> String {
    format!("{}\\{}", parent.trim_end_matches('\\'), leaf)
}
// Use Windows known folders for cleanup scope. TEMP/TMP may select only
// the optional sibling Tmp directory, never an arbitrary environment path.
pub fn env_path(key: &str) -> String {
    use windows_sys::Win32::UI::Shell::*;
    let id = match key {
        "LOCALAPPDATA" => CSIDL_LOCAL_APPDATA,
        "APPDATA" => CSIDL_APPDATA,
        "USERPROFILE" => CSIDL_PROFILE,
        "WINDIR" => CSIDL_WINDOWS,
        "ProgramData" => CSIDL_COMMON_APPDATA,
        "ProgramFiles" => CSIDL_PROGRAM_FILES,
        "ProgramFiles(x86)" => CSIDL_PROGRAM_FILESX86,
        "TMP" | "TEMP" => {
            return std::env::var(key)
                .unwrap_or_default()
                .trim_end_matches('\\')
                .to_lowercase();
        }
        _ => return String::new(),
    };
    let mut buf = [0u16; 260];
    let status = unsafe {
        SHGetFolderPathW(
            std::ptr::null_mut(),
            (id | CSIDL_FLAG_DONT_VERIFY) as i32,
            std::ptr::null_mut(),
            0,
            buf.as_mut_ptr(),
        )
    };
    if status != 0 {
        return String::new();
    }
    let end = buf.iter().position(|&n| n == 0).unwrap_or_default();
    String::from_utf16(&buf[..end])
        .unwrap_or_default()
        .trim_end_matches('\\')
        .to_lowercase()
}
pub fn under(p: &str, root: &str) -> bool {
    !root.is_empty() && (p == root || p.strip_prefix(root).is_some_and(|s| s.starts_with('\\')))
}
fn excluded(path: &str, local: &str, roam: &str) -> bool {
    matches!(
        path,
        r"c:\windows"
            | r"c:\windows.old"
            | r"c:\boot"
            | r"c:\recovery"
            | r"c:\esd"
            | r"c:\system volume information"
            | r"c:\perflogs"
            | r"c:\config.msi"
            | r"c:\documents and settings"
            | r"c:\programdata\microsoft\windows"
            | r"c:\programdata\microsoft\windows defender"
            | r"c:\programdata\microsoft\windows defender advanced threat protection"
    ) || path.starts_with(r"c:\$")
        || path.starts_with(r"c:\program files\windows")
        || path.starts_with(r"c:\program files (x86)\windows")
        || [local, roam].iter().any(|r| {
            path.strip_prefix(r).is_some_and(|s| {
                s.starts_with(r"\microsoft\windows")
                    || s.starts_with(r"\packages\microsoft.windows")
                    || s.starts_with(r"\packages\microsoftwindows.")
                    || s.ends_with("_cw5n1h2txyewy")
            })
        })
}
impl Index {
    pub fn protected(&self, i: usize) -> bool {
        let f = &self.files[i];
        (self.dirs[f.dir].system
            && !self.review_system.contains(&i)
            && !self.old_edge.contains_key(&i)
            && !(self.allowed.get(i).is_some_and(|&n| n >= rules::OPTIONAL) && rules::shell_cache(self, i)))
            || self.app_core.get(i) == Some(&true)
            || f.flags & (rules::BLOCK | 0x80000000) != 0
            || (f.dir == 0 && (BOOT_FILE.is_match(&f.name) || f.name.starts_with('$')))
            || f.name.eq_ignore_ascii_case("desktop.ini")
            || f.name.to_ascii_lowercase().starts_with("ntuser.dat")
    }
    pub fn full(&self, i: usize) -> String {
        let f = &self.files[i];
        join(&self.dirs[f.dir].path, &f.name)
    }
    pub fn scan(tick: impl Fn(usize) -> bool) -> Option<Self> {
        let start = Instant::now();
        let mut s = Self::default();
        let local = env_path("LOCALAPPDATA");
        let roam = env_path("APPDATA");
        let user = env_path("USERPROFILE");
        let roots = [
            local.clone(),
            roam.clone(),
            join(&user, "appdata\\locallow"),
            r"c:\programdata".to_string(),
            join(&local, "packages"),
            join(&local, "microsoft"),
            join(&roam, "microsoft"),
        ];
        s.dirs.push(Dir::new("C:\\".into(), 0, false));
        let mut begin = 0;

        let mut source = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
            crate::volume::Source::start(&tick)
        }))
        .ok()
        .flatten()
        .unwrap_or_default();
        s.method = source.method();
        s.dirs[0].reference = source.root;
        let mut visited = std::collections::HashSet::from([source.root]);
        let serial = source.serial_walk();
        if serial {
            s.method = "机械盘深度优先遍历".into()
        }
        let mut pending: Vec<usize> = if serial {
            (begin..s.dirs.len()).collect()
        } else {
            vec![]
        };
        let width = (rayon::current_num_threads() * 32).clamp(64, 1024);
        while if serial {
            !pending.is_empty()
        } else {
            begin < s.dirs.len()
        } {
            if !tick(s.files.len()) {
                return None;
            }
            let end = (begin + width).min(s.dirs.len());
            let batch: Vec<_> = if let Some(id) = pending.pop() {
                vec![(id, source.list(&s.dirs[id], id))]
            } else {
                (begin..end)
                    .into_par_iter()
                    .map(|id| (id, source.list(&s.dirs[id], id)))
                    .collect()
            };
            for (id, mut list) in batch {
                source.remember(&s.dirs[id], &list);
                s.skipped.append(&mut list.issues);
                let offset = s.files.len();
                s.dirs[id].bytes = list.files.iter().map(|f| f.bytes).sum();
                s.files.append(&mut list.files);
                s.dirs[id].range = offset..s.files.len();
                for (name, reference, modified, boundary) in list.folders {
                    let path = join(&s.dirs[id].path, &name);
                    let mut d = Dir::new(path.clone(), id, s.dirs[id].system);
                    d.boundary = boundary;
                    if reference != 0 && !visited.insert(reference) {
                        s.skipped.push((path, "重复目录编号".into()));
                        d.boundary = true;
                    }
                    d.reference = reference;
                    d.modified = modified;
                    d.system |= d.boundary
                        || excluded(&d.lower, &local, &roam)
                        || rules::edge_root(&d.lower, &local).is_some()
                        || (s.dirs[id].lower == roots[4] && SYSTEM_PACKAGE.is_match(&name))
                        || (matches!(
                            s.dirs[id].lower.as_str(),
                            r"c:\program files" | r"c:\program files (x86)"
                        ) || s.dirs[id].lower == join(&local, "programs"))
                            && (name.to_lowercase().starts_with("windows")
                                || name.eq_ignore_ascii_case("Internet Explorer")
                                || name.eq_ignore_ascii_case("Microsoft Update Health Tools"));
                    let next = s.dirs.len();
                    if !d.system {
                        if roots.contains(&s.dirs[id].lower) && !roots.contains(&d.lower) {
                            s.data.push(next)
                        }
                        if s.dirs[id].lower == user && !name.eq_ignore_ascii_case("AppData") {
                            s.personal.push(next)
                        }
                    }
                    if serial {
                        pending.push(next)
                    }
                    s.dirs[id].children.push(next);
                    s.dirs.push(d);
                }
            }
            begin = end;
        }
        if !tick(s.files.len()) {
            return None;
        }
        if source.finish().is_err() {
            s.method.push_str(" · 未写入缓存")
        }
        for i in (1..s.dirs.len()).rev() {
            let p = s.dirs[i].parent;
            let n = s.dirs[i].bytes;
            s.dirs[p].bytes += n;
        }
        if !tick(s.files.len()) {
            return None;
        }
        s.order = (0..s.files.len()).collect();
        s.order
            .par_sort_unstable_by_key(|&i| (std::cmp::Reverse(s.files[i].bytes), i));
        s.apps = inventory::read(&s, || tick(s.files.len()))?;
        (s.groups, s.allowed) = rules::classify(&s);
        crate::review::prepare(&mut s);
        s.cache_report = rules::cache::analyze(&mut s);
        if !tick(s.files.len()) {
            return None;
        }
        // A failed cleanup preflight does not make an indexed file unreadable.
        let refused: Vec<_> = s
            .allowed
            .par_iter()
            .enumerate()
            .filter(|(_, v)| **v != 0)
            .filter_map(|(i, _)| {
                crate::clean::preflight(&s, i)
                    .err()
                    .map(|reason| (i, reason))
            })
            .collect();
        for (i, reason) in refused {
            match reason {
                "权限不足" => s.denied.push(i),
                "文件占用" => s.busy.push(i),
                "文件已变化" | "无法读取属性" | "受保护属性" => {
                    s.allowed[i] = 0;
                    continue;
                }
                _ => {}
            }
            // Reopen under the original snapshot at confirmation. Never
            // preselect a busy or uncertain item.
            if !s.review_system.contains(&i)
                && !s.old_edge.contains_key(&i)
                && s.dirs[s.files[i].dir].system
            {
                s.allowed[i] = 0;
            } else {
                s.allowed[i] = rules::MANUAL;
            }
        }
        for group in &mut s.groups {
            group.protected = group.files.iter().all(|&i| s.allowed[i] == 0);
        }
        s.catalog = crate::search::Catalog::build(&mut s);
        s.elapsed = start.elapsed().as_secs_f64();
        Some(s)
    }
    pub fn direct_files(&self, dir: usize) -> impl Iterator<Item = usize> + '_ {
        self.dirs[dir].range.clone()
    }
    pub fn descendants(&self, dir: usize) -> Vec<usize> {
        let mut stack = vec![dir];
        let mut files = vec![];
        while let Some(d) = stack.pop() {
            stack.extend(&self.dirs[d].children);
            files.extend(self.direct_files(d));
        }
        files.sort_unstable_by_key(|&i| std::cmp::Reverse(self.files[i].bytes));
        files
    }
}
