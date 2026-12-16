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
    pub apps: Vec<inventory::App>,
    pub data: Vec<usize>,
    pub personal: Vec<usize>,
    hidden_files: Vec<File>,
    extra_files: std::collections::HashMap<usize, Vec<usize>>,
    pub elapsed: f64,
    pub system: bool,
    pub hidden: Vec<String>,
    pub allowed: Vec<u8>,
}
#[derive(Default)]
pub(crate) struct Listing {
    pub record: Option<Vec<u8>>,
    folders: Vec<(String, u64, u64)>,
    pub files: Vec<File>,
    pub issues: Vec<(String, String)>,
    hidden: Vec<File>,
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
        } else if flags & 16 != 0 {
            self.folders.push((name.into(), value, modified));
        } else {
            let file = File {
                name: name.into(),
                dir: id,
                bytes: value,
                created,
                modified,
                flags,
            };
            if !dir.system
                && ((id == 0 && (BOOT_FILE.is_match(name) || name.starts_with('$')))
                    || name.eq_ignore_ascii_case("desktop.ini")
                    || name.eq_ignore_ascii_case("ntuser.dat")
                    || name.to_ascii_lowercase().starts_with("ntuser.dat."))
            {
                self.hidden.push(file)
            } else {
                self.files.push(file)
            }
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
            list.issues
                .push((dir.path.clone(), "文件名无法解码".into()));
            continue;
        };
        let m = match entry.metadata() {
            Ok(m) => m,
            Err(e) => {
                list.issues
                    .push((entry.path().display().to_string(), e.to_string()));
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
    pub fn full(&self, i: usize) -> String {
        let f = &self.files[i];
        join(&self.dirs[f.dir].path, &f.name)
    }
    pub fn scan(base: Option<&Self>, tick: impl Fn(usize) -> bool) -> Option<Self> {
        let start = Instant::now();
        let system = base.is_some();
        let mut s = Self {
            system,
            ..Self::default()
        };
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

        if let Some(base) = base {
            s.files = base.files.clone();
            s.dirs = base.dirs.clone();
            begin = s.dirs.len();
            // The read-only pass preserves every old ID. Protected files in
            // ordinary directories are appended separately from their ranges.
            for f in &base.hidden_files {
                let mut parent = f.dir;
                loop {
                    s.dirs[parent].bytes += f.bytes;
                    if parent == 0 {
                        break;
                    }
                    parent = s.dirs[parent].parent;
                }
                s.extra_files.entry(f.dir).or_default().push(s.files.len());
                s.files.push(f.clone());
            }
            let ids: std::collections::HashMap<_, _> = base
                .dirs
                .iter()
                .enumerate()
                .map(|(i, d)| (d.path.as_str(), i))
                .collect();
            for hidden in &base.hidden {
                if fs::symlink_metadata(hidden)
                    .is_ok_and(|m| m.file_attributes() & 0x1400 == 0 && m.is_dir())
                {
                    let parent = std::path::Path::new(hidden)
                        .parent()
                        .and_then(|p| p.to_str())
                        .and_then(|p| ids.get(p))
                        .copied()
                        .unwrap_or(0);
                    let id = s.dirs.len();
                    s.dirs.push(Dir::new(hidden.clone(), parent, true));
                    s.dirs[parent].children.push(id)
                }
            }
        }
        let mut source = if system {
            crate::volume::Source::default()
        } else {
            std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
                crate::volume::Source::start(&tick)
            }))
            .ok()
            .flatten()
            .unwrap_or_default()
        };
        s.method = source.method();
        if !system {
            s.dirs[0].reference = source.root;
        }
        let mut visited = std::collections::HashSet::from([source.root]);
        let start_dir = begin;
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
                s.hidden_files.append(&mut list.hidden);
                let offset = s.files.len();
                s.dirs[id].bytes = list.files.iter().map(|f| f.bytes).sum();
                s.files.append(&mut list.files);
                s.dirs[id].range = offset..s.files.len();
                for (name, reference, modified) in list.folders {
                    let path = join(&s.dirs[id].path, &name);
                    let mut d = Dir::new(path.clone(), id, s.dirs[id].system);
                    if reference != 0 && !visited.insert(reference) {
                        s.skipped.push((path, "重复目录编号".into()));
                        continue;
                    }
                    d.reference = reference;
                    d.modified = modified;
                    d.system |= excluded(&d.lower, &local, &roam)
                        || (s.dirs[id].lower == roots[4] && SYSTEM_PACKAGE.is_match(&name))
                        || (matches!(
                            s.dirs[id].lower.as_str(),
                            r"c:\program files" | r"c:\program files (x86)"
                        ) || s.dirs[id].lower == join(&local, "programs"))
                            && (name.to_lowercase().starts_with("windows")
                                || name.eq_ignore_ascii_case("Internet Explorer")
                                || name.eq_ignore_ascii_case("Microsoft Update Health Tools"));
                    if d.system && !system {
                        s.hidden.push(d.path.clone());
                        continue;
                    }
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
        for i in (start_dir.max(1)..s.dirs.len()).rev() {
            let p = s.dirs[i].parent;
            let n = s.dirs[i].bytes;
            s.dirs[p].bytes += n;
            if p < start_dir {
                let mut a = p;
                while a != 0 {
                    a = s.dirs[a].parent;
                    s.dirs[a].bytes += n
                }
            }
        }
        if !tick(s.files.len()) {
            return None;
        }
        s.order = (0..s.files.len()).collect();
        s.order
            .par_sort_unstable_by_key(|&i| (std::cmp::Reverse(s.files[i].bytes), i));
        if !system {
            s.apps = inventory::read(&s);
            (s.groups, s.allowed) = rules::classify(&s);
            if !tick(s.files.len()) {
                return None;
            }
            // Probe a bounded sample. Every chosen file is checked again with an exclusive handle.
            let mut probe: Vec<_> = s
                .allowed
                .iter()
                .enumerate()
                .filter(|(_, l)| **l != 0)
                .map(|(i, _)| i)
                .collect();
            probe.sort_unstable_by_key(|&i| std::cmp::Reverse(s.files[i].modified));
            let (mut manual, mut standard) = (0, 0);
            for i in probe {
                let n = if s.allowed[i] == rules::MANUAL {
                    &mut manual
                } else {
                    &mut standard
                };
                if *n >= 192 {
                    continue;
                }
                *n += 1;
                let path = s.full(i);
                use std::os::windows::fs::OpenOptionsExt;
                if let Err(e) = fs::OpenOptions::new()
                    .read(true)
                    .share_mode(7)
                    .custom_flags(0x00200000)
                    .open(&path)
                {
                    let why = match e.raw_os_error() {
                        Some(32 | 33) => "文件被占用",
                        Some(5) => "读取权限不足",
                        _ => "文件已变化",
                    };
                    s.skipped.push((path, why.into()));
                    if s.allowed[i] != rules::MANUAL {
                        s.allowed[i] = 0
                    }
                }
            }
        }
        s.catalog = crate::search::Catalog::build(&mut s);
        s.elapsed = start.elapsed().as_secs_f64();
        Some(s)
    }
    pub fn direct_files(&self, dir: usize) -> impl Iterator<Item = usize> + '_ {
        self.dirs[dir]
            .range
            .clone()
            .chain(self.extra_files.get(&dir).into_iter().flatten().copied())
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
