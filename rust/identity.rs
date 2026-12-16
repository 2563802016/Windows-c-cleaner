//! Group names are evidence for display and search only. Never grant file permissions here.
use crate::{
    index::Index,
    patterns::{EXE_SKIP, VERSION_NAME},
};
use regex::Regex;
use std::collections::HashMap;
use std::path::Path;
use std::sync::LazyLock;
use winreg::{RegKey, enums::*};

pub fn generic(name: &str) -> bool {
    static COMMON: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"(?i)^(?:app|apps|application|components?|data|default|settings|saved|local|localstate|roamingstate|local storage|session storage|shared dictionary|service worker|webstorage|indexeddb|shared_proto_db|partitions|user data|profile \d+|userdata|profiles?|accounts?|public|users?|appdata|resources?|temp|storage|sdk[_. -]?storage|bin|client|programs|logs?|versions?|plugins?|launcher|updater?|x64|x86|win32|win64|v?[\d.]+|[a-f0-9-]{20,}|[a-p]{32})$").unwrap()
    });
    COMMON.is_match(name) || VERSION_NAME.is_match(name)
}
#[derive(Default)]
pub struct Products {
    by_path: HashMap<String, String>,
    packages: HashMap<String, String>,
    aliases: HashMap<String, String>,
    services: HashMap<String, String>,
}
fn add(map: &mut HashMap<String, String>, path: String, name: &str) {
    if name.trim().is_empty()
        || name.starts_with('@')
        || name.contains(['\n', '\r'])
        || generic(name)
    {
        return;
    }
    map.entry(path)
        .and_modify(|old| {
            if !old.eq_ignore_ascii_case(name) {
                old.clear()
            }
        })
        .or_insert_with(|| name.into());
}
fn key(s: &str) -> String {
    s.chars()
        .filter(|c| c.is_alphanumeric())
        .flat_map(char::to_lowercase)
        .collect()
}
fn alias(map: &mut HashMap<String, String>, s: &str, name: &str) {
    let k = key(s);
    if generic(s)
        || k.chars().count() < 3
        || matches!(
            k.as_str(),
            "misc"
                | "work"
                | "payload"
                | "assets"
                | "support"
                | "extensions"
                | "utils"
                | "user"
                | "system"
                | "common"
                | "install"
                | "setup"
                | "uninstall"
                | "runtime"
                | "windows"
                | "microsoft"
                | "google"
                | "asus"
                | "cache"
                | "caches"
                | "shared"
                | "tools"
                | "service"
                | "services"
                | "debug"
                | "error"
                | "crash"
                | "main"
                | "helper"
                | "test"
                | "config"
                | "sdk"
                | "browser"
        )
    {
        return;
    }
    add(map, k, name);
}
fn clean_name(name: &str) -> &str {
    static VERSION: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"(?i)\s+(?:版本\s*)?v?\d+\.\d+(?:\.\d+)*(?:正式版)?$").unwrap()
    });
    name[..VERSION.find(name).map_or(name.len(), |m| m.start())].trim()
}
// Read the version resource as data, never start a discovered executable.
fn product_name(path: &str) -> Option<String> {
    use windows_sys::Win32::Storage::FileSystem::{
        GetFileVersionInfoSizeW, GetFileVersionInfoW, VerQueryValueW,
    };
    let wide = |s: &str| s.encode_utf16().chain([0]).collect::<Vec<_>>();
    let path = wide(path);
    let len = unsafe { GetFileVersionInfoSizeW(path.as_ptr(), std::ptr::null_mut()) };
    if len == 0 || len > 1024 * 1024 {
        return None;
    }
    let mut buffer = vec![0u32; (len as usize).div_ceil(4)];
    if unsafe { GetFileVersionInfoW(path.as_ptr(), 0, len, buffer.as_mut_ptr().cast()) } == 0 {
        return None;
    }
    let query = |field: &str, unit: usize| -> Option<&[u8]> {
        let mut ptr = std::ptr::null_mut();
        let mut n = 0;
        if unsafe {
            VerQueryValueW(
                buffer.as_ptr().cast(),
                wide(field).as_ptr(),
                &mut ptr,
                &mut n,
            )
        } == 0
        {
            return None;
        }
        let start = (ptr as usize).checked_sub(buffer.as_ptr() as usize)?;
        // Both Win32 results point inside the original version data. Translation
        // lengths count bytes and string lengths count UTF-16 code units.
        let bytes =
            unsafe { std::slice::from_raw_parts(buffer.as_ptr().cast::<u8>(), len as usize) };
        bytes.get(start..start.checked_add(n as usize * unit)?)
    };
    for t in query(r"\VarFileInfo\Translation", 1)?
        .chunks_exact(4)
        .take(8)
    {
        let field = format!(
            r"\StringFileInfo\{:02X}{:02X}{:02X}{:02X}\ProductName",
            t[1], t[0], t[3], t[2]
        );
        let Some(bytes) = query(&field, 2) else {
            continue;
        };
        if bytes.len() > 320 {
            continue;
        }
        let text = String::from_utf16(
            &bytes
                .chunks_exact(2)
                .map(|p| u16::from_le_bytes([p[0], p[1]]))
                .collect::<Vec<_>>(),
        )
        .ok()?;
        let name = clean_name(text.trim_end_matches('\0').trim());
        if !name.is_empty()
            && !generic(name)
            && !name.chars().any(char::is_control)
            && !matches!(
                name.to_lowercase().as_str(),
                "electron" | "microsoft® windows® operating system" | "java" | "python" | "node.js"
            )
        {
            return Some(name.to_string());
        }
    }
    None
}

impl Products {
    pub fn new(idx: &Index) -> Self {
        let mut p = Self::default();
        for a in idx.apps.iter().filter(|a| !a.review) {
            let name = clean_name(&a.name);
            if a.registry != 0 || a.kind == "商店应用" {
                alias(&mut p.aliases, name, name);
                if let Some(stem) = Path::new(&a.icon).file_stem().and_then(|s| s.to_str()) {
                    alias(&mut p.aliases, stem, name);
                }
            }
            if a.kind == "商店应用" {
                add(
                    &mut p.packages,
                    a.id.split('_').next().unwrap_or("").to_lowercase(),
                    &a.name,
                );
            } else if a.registry != 0 {
                add(&mut p.by_path, a.path.to_lowercase(), name);
                let mut parts = a.path.rsplit('\\').filter(|s| !generic(s));
                if let Some(leaf) = parts.next() {
                    alias(&mut p.aliases, leaf, name)
                }
            }
        }
        // A service may be registered only in the newest version of a component.
        // Match its executable in older versions before sharing the display name.
        if let Ok(services) = RegKey::predef(HKEY_LOCAL_MACHINE)
            .open_subkey_with_flags(r"SYSTEM\CurrentControlSet\Services", KEY_READ)
        {
            let mut programs = HashMap::new();
            for key in services.enum_keys().flatten() {
                let Ok(k) = services.open_subkey_with_flags(key, KEY_READ) else {
                    continue;
                };
                let Ok(image) = k.get_value::<String, _>("ImagePath") else {
                    continue;
                };
                let image = image.trim().trim_start_matches('"').to_lowercase();
                if !image.starts_with("c:\\") || image.starts_with("c:\\windows\\") {
                    continue;
                }
                let Some(end) = image.find(".exe") else {
                    continue;
                };
                let Some((dir, exe)) = image[..end + 4].rsplit_once('\\') else {
                    continue;
                };
                let Ok(name) = k.get_value::<String, _>("DisplayName") else {
                    continue;
                };
                let root = dir
                    .rsplit_once('\\')
                    .filter(|(_, version)| VERSION_NAME.is_match(version))
                    .map_or(dir, |(root, _)| root);
                add(&mut programs, format!("{root}\\{exe}"), &name);
            }
            for d in idx
                .dirs
                .iter()
                .filter(|d| !d.system && !d.range.is_empty() && VERSION_NAME.is_match(d.leaf()))
            {
                let root = &idx.dirs[d.parent].lower;
                for i in d.range.clone() {
                    let exe = &idx.files[i].name;
                    if !exe.to_ascii_lowercase().ends_with(".exe") {
                        continue;
                    }
                    if let Some(name) = programs.get(&format!("{}\\{}", root, exe.to_lowercase())) {
                        if !name.is_empty() {
                            add(&mut p.services, d.lower.clone(), name)
                        }
                    }
                }
            }
        }
        // A separate pass makes attribution independent of traversal order.
        // Match executables at an installation root or inside its bin/version directory.
        for d in &idx.dirs {
            if d.system || d.range.is_empty() {
                continue;
            }
            let mut root = d;
            // Only structural wrappers can be folded into an installation.
            // Never promote Update/Components/Launcher to the whole vendor.
            while root.parent != 0
                && (VERSION_NAME.is_match(root.leaf())
                    || matches!(
                        root.leaf().to_ascii_lowercase().as_str(),
                        "bin" | "x64" | "x86" | "win32" | "win64" | "application"
                    ))
                && !p.by_path.contains_key(&root.lower)
            {
                root = &idx.dirs[root.parent];
            }
            let mut programs = d
                .range
                .clone()
                .filter(|&i| {
                    let f = &idx.files[i];
                    f.name.to_ascii_lowercase().ends_with(".exe")
                        && !EXE_SKIP.is_match(&f.name)
                        && f.flags & 0x1404 == 0
                })
                .peekable();
            let Some(&first) = programs.peek() else {
                continue;
            };
            if let Some(name) = p.by_path.get(&root.lower).filter(|n| !n.is_empty()) {
                for i in programs {
                    let exe = &idx.files[i].name;
                    alias(&mut p.aliases, &exe[..exe.len() - 4], name)
                }
                continue;
            }
            // Portable applications often have no uninstall record. Only examine
            // an identifiable main binary, never guess from one of many helpers.
            if root.parent == 0
                || root.lower.contains("\\temp\\")
                || root.lower.contains("\\cache\\")
                || root.lower.contains("\\node_modules\\")
                || root.lower.contains("\\.git\\")
                || root.lower.contains("\\appdata\\local\\packages\\")
                || generic(root.leaf())
            {
                continue;
            }
            let root_key = key(root.leaf());
            let mut ids = programs.take(32).collect::<Vec<_>>();
            let main = if ids.len() == 1 {
                first
            } else {
                ids.retain(|&i| {
                    let n = &idx.files[i].name;
                    key(&n[..n.len() - 4]) == root_key
                });
                if ids.len() != 1 {
                    continue;
                }
                ids[0]
            };
            let f = &idx.files[main];
            let stem = &f.name[..f.name.len() - 4];
            if generic(stem) || stem.to_ascii_lowercase().contains("helper") {
                continue;
            }
            let paths_match = key(stem) == root_key;
            let nearby_cache = root
                .children
                .iter()
                .any(|&i| crate::patterns::BUCKET.is_match(idx.dirs[i].leaf()));
            let software_dir = root.lower.starts_with("c:\\program files")
                || root.lower.contains("\\appdata\\local\\programs\\");
            if !(paths_match || nearby_cache || software_dir) {
                continue;
            }
            if let Some(name) = product_name(&idx.full(main)) {
                if name.to_ascii_lowercase().contains("elevation service") {
                    continue;
                }
                alias(&mut p.aliases, stem, &name);
                alias(&mut p.aliases, root.leaf(), &name);
                alias(&mut p.aliases, &name, &name);
                if paths_match || d.lower == root.lower || VERSION_NAME.is_match(d.leaf()) {
                    add(&mut p.by_path, root.lower.clone(), &name)
                }
            } else if nearby_cache && !software_dir {
                alias(&mut p.aliases, stem, root.leaf())
            }
        }
        p
    }
    pub fn lookup(&self, name: &str) -> Option<&str> {
        static SUFFIX: LazyLock<Regex> = LazyLock::new(|| {
            Regex::new(r"(?i)(?:[._ -]+(?:cache[s]?|logs?|updater|shell|crashdumps|temp|sdk|user data)|\.exe)$").unwrap()
        });
        let exact = key(name);
        let hit = self.aliases.get(&exact).or_else(|| {
            let m = SUFFIX.find(name)?;
            self.aliases.get(&key(&name[..m.start()]))
        })?;
        (!hit.is_empty()).then_some(hit)
    }
    pub fn file_owner(&self, name: &str) -> Option<&str> {
        static FILE: LazyLock<Regex> = LazyLock::new(|| {
            Regex::new(r"(?i)^(.+?)(?:\.exe)?(?:[._-]\d+)*\.(?:cache|x?log|alog|blog|dmp|tmp)(?:[._-]\d+)*(?:\.(?:gz|zip|zst|old|bak))?$").unwrap()
        });
        self.lookup(FILE.captures(name)?.get(1)?.as_str())
    }
    pub fn service(&self, path: &str) -> Option<&str> {
        self.services
            .get(path)
            .filter(|s| !s.is_empty())
            .map(String::as_str)
    }
    pub fn package(&self, id: &str) -> String {
        let stem = id.split('_').next().unwrap_or(id);
        self.packages
            .get(&stem.to_lowercase())
            .filter(|n| !n.is_empty())
            .cloned()
            .unwrap_or_else(|| stem.into())
    }
    pub fn registered(&self, path: &str) -> Option<&str> {
        self.by_path
            .get(path)
            .filter(|s| !s.is_empty())
            .map(String::as_str)
    }
}
