use crate::{
    identity::{Products, generic},
    index::*,
    inventory,
    patterns::*,
};
use regex::Regex;
use std::{
    collections::{HashMap, HashSet},
    sync::LazyLock,
    time::{SystemTime, UNIX_EPOCH},
};
const DAY: u64 = 864_000_000_000;
pub const BLOCK: u32 = 0x1 | 0x4 | 0x10 | 0x40 | 0x400 | 0x1000 | 0x4000;
pub const MANUAL: u8 = 1;
pub const OPTIONAL: u8 = 2;
pub const AUTO: u8 = 3;
pub struct Group {
    pub dir: usize,
    pub owner: String,
    pub kind: &'static str,
    pub keywords: String,
    pub files: Vec<usize>,
    pub protected: bool,
    pub temp: bool,
}
const LOG: &str = "诊断日志";
const CACHE: &str = "应用缓存";
const TEMP: &str = "临时文件";
const DB: &str = "数据库日志";
const OLD: &str = "并存旧版本";

macro_rules! re {
    ($pattern:literal) => {{
        static R: LazyLock<Regex> =
            LazyLock::new(|| Regex::new(concat!("(?i)", $pattern)).unwrap());
        &*R
    }};
}
pub(crate) mod cache;

pub fn now() -> u64 {
    116444736000000000
        + SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .unwrap_or_default()
            .as_nanos() as u64
            / 100
}
fn data_name(s: &str) -> bool {
    DATA_FILE.is_match(s) || s.eq_ignore_ascii_case("index")
}
// Additional formats require a real log directory. Do not treat arbitrary
// archives, text files or database sidecars elsewhere as diagnostics.
fn directory_log(name: &str) -> bool {
    re!(r"^(?:.+\.(?:x?log|alog|blog|clog|slog|logcat|logfile)|(?:debug|trace|error|runtime|client|sdk|app|log)(?:[._-]\d+)*)(?:[._-]\d+)*(?:\.(?:zip|gz|bz2|xz|zst|zstd|lz4|txt|old|bak|enc))?$").is_match(name)
        || re!(r"^(?:\d{4}[-_]?\d{2}[-_]?\d{2})(?:[._-]\d+)*(?:\.(?:txt|gz|zst|zip))?$").is_match(name)
}
const GRADLE: &str = "构建缓存";
fn gradle_payload(rel: &str, name: &str) -> bool {
    let first = rel
        .trim_start_matches('\\')
        .split('\\')
        .next()
        .unwrap_or_default();
    if !re!(r"^(?:(?:jars|modules|transforms|build-cache|kotlin-dsl|file-changes)-\d+|\d+(?:\.\d+){1,3}(?:-[a-z0-9.-]+)?)$").is_match(first)
        || re!(r"(?:^|\\)(?:journal(?:-\d+)?|locks?|fileHashes|fileContent|executionHistory|metadata-[\d.]+|scripts?|credentials|secrets|keys|src|projects?|\.git)(?:\\|$)").is_match(rel){
        return false
    }
    re!(r"\.(?:jar|aar|pom|module|class|kotlin_module|dex|kotlin_metadata|hprof|bin|kotlin_builtins|klib|apk|ap_|flat|zip|sha1|sha256|sha512|md5)$|^[a-f0-9]{32,64}$").is_match(name)
}
fn private_log(d: &Dir, f: &File, db: bool) -> bool {
    db || DATABASE_PATH.is_match(&d.path)
        || DATABASE_NAME.is_match(&f.name)
        || PRIVATE_LOG.is_match(&d.path)
        || re!(r"\.(docx?|xlsx?|pptx?|pdf|zip|7z|jpg|png|mp4|db|sqlite|exe|dll)\.")
            .is_match(&f.name)
}
pub fn temp_auto(rel: &str, f: &File, now: u64) -> bool {
    f.bytes!=0 && f.flags&2==0 && f.created>0 && f.modified>0 && f.created<=now-7*DAY && f.modified<=now-7*DAY &&
    re!(r"\.(tmp|temp|etl|dmp|cache|blob)$").is_match(&f.name) &&
    !PRIVATE_AREA.is_match(rel) && !rel.split('\\').any(|p|LOG_FOLDER.is_match(p)) &&
    !re!(r"(?:^|\\)(?:recovery|autosave|unsaved|backup|workspace|workspaces|work|tasks?|output|exports?|\.git|archives?)(?:\\|$)|\.(?:docx?|xlsx?|pptx?|pdf|zip|7z|jpg|png|mp4|db|sqlite|exe|dll)\.").is_match(rel)
}
fn manual_dir(path: &str, user: &str) -> bool {
    if !path.starts_with("c:\\")
        || path.len() <= 3
        || path.encode_utf16().count() > 253
        || NO_FOLDER.is_match(path)
    {
        return false;
    }
    if let Some((profiles, _)) = user.rsplit_once('\\') {
        if under(path, profiles) && !under(path, user) {
            return false;
        }
    }
    !path[3..]
        .split('\\')
        .any(|s| s.is_empty() || s.ends_with(['.', ' ']) || s.contains(['/', ':']))
}
fn label(name: &str) -> &str {
    match name.to_ascii_lowercase().as_str() {
        "xwechat" | "wechat" | "weixin" => "微信",
        "wxwork" | "wecom" => "企业微信",
        "qqnt" | "qq" => "QQ",
        "feishu" | "larkshell" | "feishushell" | "lark" => "飞书",
        "dingtalk" | "dingding" => "钉钉",
        _ => name,
    }
}
fn kind(name: &str) -> Option<&'static str> {
    if SAVED_DATA.is_match(name) {
        return Some("游戏存档");
    }
    if name.eq_ignore_ascii_case("history") {
        return Some("历史记录");
    }
    if LOG_FOLDER.is_match(name) {
        return Some(LOG);
    }
    if !CACHE_NAME.is_match(name)
        && !BUCKET.is_match(name)
        && !CACHE_LEAF.is_match(&format!("\\{name}"))
    {
        return None;
    }
    let s = name.to_lowercase();
    Some(if s.contains("update") || s.contains("crx_") {
        "更新与安装"
    } else if s.contains("crash") || s.contains("dump") {
        "崩溃转储"
    } else if s.contains("temp") || s.contains("tmp") {
        TEMP
    } else {
        CACHE
    })
}
fn loose(name: &str) -> Option<&'static str> {
    if LOG_NAME.is_match(name) {
        return Some(LOG);
    }
    if !LOOSE_NAME.is_match(name) {
        return None;
    }
    Some(
        match name.rsplit('.').next()?.to_ascii_lowercase().as_str() {
            "tmp" | "temp" => TEMP,
            "cache" => CACHE,
            "dmp" | "mdmp" | "hdmp" => "崩溃转储",
            _ => "未完成下载",
        },
    )
}

fn has(idx: &Index, d: usize, name: &str) -> bool {
    idx.dirs[d]
        .range
        .clone()
        .any(|i| idx.files[i].name.eq_ignore_ascii_case(name))
}
fn chromium(idx: &Index, d: usize) -> bool {
    let mut index = false;
    let mut data = false;
    for i in idx.dirs[d].range.clone() {
        let f = &idx.files[i];
        if f.bytes == 0 || f.flags & 4 != 0 {
            continue;
        }
        index |= f.name.eq_ignore_ascii_case("index");
        data |= DATA_FILE.is_match(&f.name);
        if index && data {
            return true;
        }
    }
    false
}
// Evidence belongs to the enclosing cache, including sibling script stores.
fn verified_caches(idx: &Index) -> HashSet<usize> {
    let mut verified = HashSet::new();
    for (id, d) in idx.dirs.iter().enumerate() {
        if d.system || d.range.len() < 2 {
            continue;
        }
        let parent = &idx.dirs[d.parent];
        let root = match d.lower.rsplit('\\').next().unwrap() {
            "cache_data" => d.parent,
            "js" | "wasm" if parent.leaf().eq_ignore_ascii_case("code cache") => d.parent,
            _ => id,
        };
        let r = &idx.dirs[root];
        if (WEB_CONTAINER.is_match(r.leaf()) || CACHE_LEAF.is_match(&r.lower)) && chromium(idx, id)
        {
            verified.insert(root);
        }
    }
    verified
}
// Scope these exceptions to the current user's actual app data roots.
fn app_cache_payload(dir: &str, local: bool, name: &str) -> bool {
    if local {
        // Keep extracted Yarn dependencies intact, including their metadata.
        if dir.starts_with("yarn\\") {
            return name.eq_ignore_ascii_case(".yarn-tarball.tgz")
                && re!(r"^yarn\\cache\\v6\\npm-[^\\]+\\node_modules\\(?:@[^\\]+\\)?[^\\]+$")
                    .is_match(dir);
        }
        if dir.starts_with("npm-cache\\") {
            return re!(r"^npm-cache\\_cacache\\content-v2\\sha512\\[a-f0-9]{2}\\[a-f0-9]{2}$")
                .is_match(dir)
                && re!(r"^[a-f0-9]{124}$").is_match(name);
        }
        if dir.starts_with("pip\\") {
            return re!(r"^pip\\cache\\http(?:-v2)?(?:\\[a-f0-9]){5}$").is_match(dir)
                && re!(r"^[a-f0-9]{56}(?:\.body)?$").is_match(name);
        }
    } else if dir == r"code\cachedextensionvsixs" {
        return re!(
            r"^[a-z0-9-]+\.[a-z0-9-]+-\d+\.\d+\.\d+(?:-win32-(?:x64|arm64|ia32))?(?:\.vsix)?$"
        )
        .is_match(name);
    }
    if !data_name(name) && !name.eq_ignore_ascii_case("the-real-index") {
        return false;
    }
    let path = dir.strip_suffix("\\index-dir").unwrap_or(dir);
    if local {
        re!(r"^(?:steam\\htmlcache|epicgameslauncher\\saved\\webcache(?:_\d+)?|battle\.net\\browsercaches\\(?:common|\d+))\\(?:default\\)?(?:cache(?:\\cache_data)?|code cache\\(?:js|wasm)|(?:gpu|shader|grshader|graphitedawn|dawn)cache)$").is_match(path)
    } else {
        re!(r"^code\\(?:cache(?:\\cache_data)?|code cache\\(?:js|wasm)|gpucache|cacheddata\\[a-f0-9]{40}\\chrome\\(?:js|wasm))$").is_match(path)
    }
}

fn cache_rule(
    idx: &Index,
    root: usize,
    rel: &str,
    part: &str,
    f: &File,
    now: u64,
    verified: bool,
) -> u8 {
    let d = &idx.dirs[root];
    let leaf = d.lower.rsplit('\\').next().unwrap();
    let pieces: Vec<_> = rel.split('\\').collect();
    let n = pieces.len();
    let standard=n>=2 && n<=6 && !re!(r"^(windows|packages|temp|programs|virtualstore|system|package cache|microsoft\.windows.*)$").is_match(pieces[0]);
    let profile = standard
        && (4..=5).contains(&n)
        && pieces[n - 3] == "user data"
        && re!(r"^(default|profile \d+)$").is_match(pieces[n - 2]);
    let simple = standard
        && (n == 2
            || n == 3 && pieces[1] == "user data"
            || n == 4 && pieces[2] == "user data"
            || profile);
    if standard
        && match leaf {
            "entries" => {
                n >= 5
                    && pieces[n - 2] == "cache2"
                    && pieces[n - 4] == "profiles"
                    && re!(r"^[a-f0-9]{40}$").is_match(part)
            }
            "content-v2" => {
                n == 3
                    && pieces[1] == "_cacache"
                    && re!(r"^sha(?:256|512)\\[a-f0-9]{2}\\[a-f0-9]{2}\\[a-f0-9]{60,124}$")
                        .is_match(part)
            }
            "http-v2" => {
                n == 3
                    && pieces[1] == "cache"
                    && re!(r"^(?:[a-f0-9]\\){5}[a-f0-9]{56}(?:\.body)?$").is_match(part)
            }
            "dxcache" | "glcache" | "vkcache" => {
                simple && re!(r"^[a-f0-9]{8,64}\.(nvph|dxcache|glcache|bin|toc)$").is_match(part)
            }
            _ => false,
        }
    {
        return OPTIONAL;
    }
    let code = leaf == "code cache";
    if !(WEB_CONTAINER.is_match(leaf) || CACHE_LEAF.is_match(&d.lower)) {
        return MANUAL;
    }
    let mut p = part;
    if code {
        let Some(s) = p.strip_prefix("js\\").or_else(|| p.strip_prefix("wasm\\")) else {
            return MANUAL;
        };
        p = s;
    }
    p = p.strip_prefix("cache_data\\").unwrap_or(p);
    if !(data_name(p) || p == "index-dir\\the-real-index") {
        return MANUAL;
    }
    let recognized = simple
        && (code
            || leaf == "cache"
            || re!(r"^(gpu|shader|grshader|graphitedawn|dawn)cache$").is_match(leaf))
        && (code
            || has(idx, root, "data_0")
            || d.children.iter().any(|&i| {
                matches!(
                    idx.dirs[i].leaf().to_lowercase().as_str(),
                    "cache_data" | "index-dir"
                )
            }));
    if !recognized && !(verified && (f.dir == root || idx.dirs[f.dir].parent == root)) {
        return MANUAL;
    }
    if recognized
        && profile
        && (leaf == "cache" || code)
        && f.modified <= now - 7 * DAY
        && has(idx, d.parent, "Preferences")
        && has(idx, idx.dirs[d.parent].parent, "Local State")
    {
        AUTO
    } else {
        OPTIONAL
    }
}
// Managed installations can share hard links across Edge, WebView2 and
// EdgeCore. Inventory whole version folders, never individual leftover files.
pub fn edge_root(path: &str, local: &str) -> Option<&'static str> {
    let product = path
        .strip_prefix(r"c:\program files (x86)\microsoft\")
        .or_else(|| path.strip_prefix(r"c:\program files\microsoft\"))
        .or_else(|| path.strip_prefix(local)?.strip_prefix(r"\microsoft\"))?;
    match product {
        r"edge\application" => Some("Edge"),
        r"edgewebview\application" => Some("Edge WebView2"),
        "edgecore" => Some("EdgeCore"),
        _ => None,
    }
}

pub fn edge_versions(idx: &Index, local: &str) -> Vec<(usize, &'static str, bool)> {
    let mut rows = Vec::new();
    for root in &idx.dirs {
        let Some(product) = edge_root(&root.lower, local) else {
            continue;
        };
        let mut versions = Vec::new();
        for &id in &root.children {
            let d = &idx.dirs[id];
            if d.boundary || d.bytes == 0 {
                continue;
            }
            let Some(v) = d
                .leaf()
                .split('.')
                .map(|s| s.parse::<u32>().ok())
                .collect::<Option<Vec<_>>>()
            else {
                continue;
            };
            if v.len() == 4 {
                versions.push((v, id));
            }
        }
        versions.sort_unstable();
        if let Some((newest, _)) = versions.last() {
            for (v, id) in &versions {
                rows.push((*id, product, v < newest))
            }
        }
    }
    rows
}

fn installer_name(name: &str) -> bool {
    re!(r"\.(?:msi|msix|msixbundle|appx|appxbundle|msu|msp)$").is_match(name)
        || re!(r"^(?:.*(?:setup|installer|安装包|安装程序).*|install(?:[-_. ][^\\]*)?)\.exe$")
            .is_match(name)
            && !re!(r"(?:unins|uninstall|卸载)").is_match(name)
}

fn older_versions(idx: &Index) -> HashSet<usize> {
    let mut winners = HashMap::<(usize, String), ([u32; 4], usize)>::new();
    let mut old = HashSet::new();
    for (id, d) in idx.dirs.iter().enumerate() {
        let Some(m) = VERSION_NAME.captures(d.leaf()) else {
            continue;
        };
        let mut v = [0; 4];
        for (p, n) in m[1].split('.').enumerate() {
            v[p] = n.parse().unwrap_or_default()
        }
        let mut stack = vec![id];
        while let Some(k) = stack.pop() {
            let folder = &idx.dirs[k];
            stack.extend(&folder.children);
            for j in folder.range.clone() {
                let f = &idx.files[j];
                if !re!(r"\.(exe|dll)$").is_match(&f.name) {
                    continue;
                }
                let key = (
                    d.parent,
                    join(&folder.lower[d.lower.len()..], &f.name.to_lowercase()),
                );
                let best = winners.entry(key).or_insert((v, id));
                if v > best.0 {
                    old.insert(best.1);
                    *best = (v, id)
                } else if v < best.0 {
                    old.insert(id);
                }
            }
        }
    }
    old
}
struct Roots {
    local: String,
    roam: String,
    user: String,
    shared: String,
    low: String,
    temps: Vec<String>,
    names: HashMap<String, String>,
    vendors: HashSet<usize>,
    products: Products,
    gradle: String,
}
impl Roots {
    fn new(idx: &Index) -> Self {
        let local = env_path("LOCALAPPDATA");
        let user = env_path("USERPROFILE");
        let mut temps = vec![join(&local, "temp")];
        let tmp = join(&local, "tmp");
        if env_path("TMP") == tmp || env_path("TEMP") == tmp {
            temps.push(tmp)
        }
        let mut roots = Self {
            local,
            low: join(&user, "appdata\\locallow"),
            roam: env_path("APPDATA"),
            shared: env_path("ProgramData"),
            gradle: join(&user, r".gradle\caches"),
            user,
            temps,
            names: inventory::aliases(&idx.apps),
            vendors: HashSet::new(),
            products: Products::new(idx),
        };
        for &id in &idx.data {
            let d = &idx.dirs[id];
            if d.children.iter().any(|&k| {
                let name = idx.dirs[k].leaf();
                label(name) != name || roots.names.contains_key(&name.to_lowercase())
            }) || d
                .children
                .iter()
                .filter(|&&k| {
                    !generic(idx.dirs[k].leaf())
                        && kind(idx.dirs[k].leaf()).is_none()
                        && idx.dirs[k]
                            .children
                            .iter()
                            .any(|&x| kind(idx.dirs[x].leaf()).is_some())
                })
                .take(2)
                .count()
                > 1
            {
                roots.vendors.insert(id);
            }
        }
        roots
    }
    fn owner(&self, idx: &Index, id: usize, portable: &[Option<usize>]) -> String {
        let d = &idx.dirs[id];
        if self.temps.contains(&d.lower) {
            return "临时文件".into();
        }
        if d.lower == join(&self.local, "crashdumps") {
            return "应用崩溃与内存转储".into();
        }
        if d.lower == join(&self.local, "d3dscache") {
            return "DirectX 着色器缓存".into();
        }
        if d.lower == join(&self.user, ".cache") {
            return "用户缓存".into();
        }
        if under(&d.lower, &self.gradle) {
            return "Gradle".into();
        }
        if d.leaf().eq_ignore_ascii_case("__pycache__") {
            return "Python".into();
        }
        if d.leaf().eq_ignore_ascii_case(".pytest_cache") {
            return "pytest".into();
        }
        if d.lower.contains(r"\appdata\local\packages\") {
            let mut parts = d.path.split('\\');
            if parts.any(|p| p.eq_ignore_ascii_case("packages")) {
                if let Some(package) = parts.next() {
                    return self.products.package(package);
                }
            }
        }
        let mut cur = id;
        let mut child = id;
        let mut fallback = None;
        let mut service = None;
        let mut matched = None;
        while cur > 0 {
            let here = &idx.dirs[cur];
            let up = &idx.dirs[here.parent];
            if label(here.leaf()) != here.leaf()
                && [&self.local, &self.roam, &self.low, &self.shared].contains(&&up.lower)
            {
                return label(here.leaf()).into();
            }
            if let Some(name) = self
                .products
                .service(&here.lower)
                .filter(|n| !n.to_lowercase().contains("elevation service"))
            {
                if !here.leaf().eq_ignore_ascii_case("application")
                    && !up.leaf().eq_ignore_ascii_case("application")
                {
                    return name.into();
                }
            }
            if let Some(name) = self.products.registered(&here.lower) {
                return name.into();
            }
            let first = here.leaf();
            if service.is_none() {
                service = self.products.service(&here.lower)
            }
            if matched.is_none() && !generic(first) {
                matched = self.products.lookup(first)
            }
            let second = idx.dirs[child].leaf();
            if [&self.local, &self.roam, &self.low, &self.shared].contains(&&up.lower) {
                if label(first) != first {
                    return self.display(first);
                }
                if label(second) != second {
                    return self.display(second);
                }
                if let Some(name) = self.products.lookup(first).or(matched) {
                    return name.into();
                }
                if child != cur
                    && !generic(second)
                    && kind(second).is_none()
                    && (self.vendors.contains(&cur)
                        || second.contains(' ')
                        || first.eq_ignore_ascii_case("Microsoft")
                        || self.names.contains_key(&second.to_lowercase())
                        || label(second) != second)
                {
                    return self.display(second);
                }
                if generic(first)
                    || kind(first).is_some()
                        && (first.eq_ignore_ascii_case("cache")
                            || first.eq_ignore_ascii_case("logs"))
                {
                    return format!("{} · {}", up.leaf(), first);
                }
                return self.display(first);
            }
            if up.lower == self.user {
                if first.eq_ignore_ascii_case("appdata") {
                    return "用户应用数据".into();
                }
                if first.starts_with('.') && !generic(first) && first.len() > 1 {
                    return self.display(first.trim_start_matches('.'));
                }
                if first.eq_ignore_ascii_case("saved games") {
                    return "游戏存档".into();
                }
                if first.ends_with(" Cloud Files") {
                    return first.into();
                }
            }
            if up.lower == join(&self.user, "documents")
                && re!(r"[ _.-](files|data)$").is_match(first)
            {
                return self.display(re!(r"[ _.-](files|data)$").replace(first, "").as_ref());
            }
            if matches!(
                up.lower.as_str(),
                r"c:\program files" | r"c:\program files (x86)"
            ) {
                if let Some(name) = matched {
                    return name.into();
                }
                if let Some(name) =
                    service.filter(|n| !n.to_lowercase().contains("elevation service"))
                {
                    return name.into();
                }
                if child != cur && !generic(second) && kind(second).is_none() {
                    if let Some(name) = self.names.get(&second.to_lowercase()) {
                        return name.clone();
                    }
                    if second.to_lowercase().starts_with(&first.to_lowercase()) {
                        return second.into();
                    }
                    return format!("{first} {second}");
                }
                return self.display(first);
            }
            if (cur != id || portable[id] == Some(id))
                && fallback.is_none()
                && !generic(first)
                && kind(first).is_none()
            {
                fallback = Some(cur)
            }
            child = cur;
            cur = here.parent;
        }
        // An actual enclosing portable app is stronger than a name-only
        // match on a single directory somewhere below it.
        if let Some(p) = portable[id].filter(|&p| !generic(idx.dirs[p].leaf())) {
            return self.display(idx.dirs[p].leaf());
        }
        if let Some(name) = matched.or(service) {
            return name.into();
        }
        let base = portable[id]
            .filter(|&p| !generic(idx.dirs[p].leaf()))
            .or(fallback);
        base.map(|p| self.display(idx.dirs[p].leaf()))
            .unwrap_or_else(|| "未识别软件".into())
    }
    fn display(&self, name: &str) -> String {
        if label(name) != name {
            return label(name).into();
        }
        if let Some(product) = self.products.lookup(name) {
            return product.into();
        }
        self.names
            .get(&name.to_lowercase())
            .cloned()
            .unwrap_or_else(|| name.to_owned())
    }
}
// Only these current-user shell and shader cache layouts may be attributed
// to Windows. A directory name such as "Cache" never grants this exception.
fn windows_payload(relative_dir: &str, name: &str) -> Option<&'static str> {
    if relative_dir == r"microsoft\windows\explorer" {
        if re!(r"^thumbcache_(?:[0-9]{2,4}|wide|wide_alternate|sr|exif|custom_stream)\.db$")
            .is_match(name)
        {
            return Some("缩略图缓存");
        }
        if re!(r"^iconcache_(?:[0-9]{2,4}|wide|wide_alternate|custom_stream)\.db$").is_match(name) {
            return Some("图标缓存");
        }
    }
    if re!(r"^d3dscache(?:\\[0-9a-f]{16})?$").is_match(relative_dir)
        && re!(r"^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}\.dxcache$").is_match(name)
    {
        return Some("DirectX 缓存");
    }
    None
}

pub fn shell_cache(idx: &Index, i: usize) -> bool {
    let f = &idx.files[i];
    let local = env_path("LOCALAPPDATA");
    !local.is_empty()
        && idx.dirs[f.dir].lower == join(&local, r"microsoft\windows\explorer")
        && windows_payload(r"microsoft\windows\explorer", &f.name).is_some()
}

fn add_windows_caches(idx: &Index, local: &str, groups: &mut Vec<Group>, allowed: &mut [u8]) {
    if local.is_empty() {
        return;
    }
    let mut by_kind = std::collections::BTreeMap::<(usize, &str), Vec<usize>>::new();
    for (id, d) in idx.dirs.iter().enumerate() {
        if d.boundary || d.range.is_empty() {
            continue;
        }
        let Some(rel) = d
            .lower
            .strip_prefix(local)
            .and_then(|s| s.strip_prefix('\\'))
        else {
            continue;
        };
        if rel != r"microsoft\windows\explorer"
            && rel != "d3dscache"
            && !rel.starts_with("d3dscache\\")
        {
            continue;
        }
        let root = if rel.starts_with("d3dscache\\") {
            d.parent
        } else {
            id
        };
        for i in d.range.clone() {
            let f = &idx.files[i];
            if f.flags & (BLOCK | 2 | 0x80000000) != 0
                || f.bytes == 0
                || f.modified == 0
                || f.created == 0
            {
                continue;
            }
            if let Some(kind) = windows_payload(rel, &f.name) {
                by_kind.entry((root, kind)).or_default().push(i);
                allowed[i] = OPTIONAL;
            }
        }
    }
    if by_kind.is_empty() {
        return;
    }
    // Prevent any overlap with generic GPU detection, including on rescan.
    let ids: HashSet<_> = by_kind.values().flatten().copied().collect();
    for g in groups.iter_mut() {
        g.files.retain(|i| !ids.contains(i));
    }
    groups.retain(|g| !g.files.is_empty());
    for ((dir, kind), files) in by_kind {
        groups.push(Group {
            dir,
            kind,
            owner: "Windows".into(),
            keywords: format!("Windows Win 系统缓存 {kind}"),
            files,
            temp: false,
            protected: false,
        });
    }
}

// Fill gaps left by the product rules. A cache name is evidence for the
// inventory only. It never grants deletion, including in protected trees.
fn collect_cache_evidence(
    idx: &Index,
    roots: &Roots,
    portable: &[Option<usize>],
    groups: &mut Vec<Group>,
    allowed: &[u8],
) {
    let mut covered = vec![false; idx.files.len()];
    for group in groups.iter() {
        for &i in &group.files {
            if group.kind == CACHE || allowed[i] != 0 {
                covered[i] = true;
            }
        }
    }
    let mut inherited = vec![None; idx.dirs.len()];
    let mut buckets = HashMap::<usize, usize>::new();
    for (id, d) in idx.dirs.iter().enumerate() {
        if d.boundary {
            continue;
        }
        let named=re!(r"(?:^|[ ._-])caches?(?:$|[ ._-])|缓存|^(?:Code Cache|GPUCache|Cache_Data|cache2|LocalCache)$").is_match(d.leaf());
        inherited[id] = inherited[d.parent].or(named.then_some(id));
        for i in d.range.clone() {
            if covered[i] || idx.files[i].bytes == 0 {
                continue;
            }
            let root = if let Some(root) = inherited[id] {
                root
            } else if re!(r"(?:^|[._ -])caches?(?:$|[._ -])|缓存").is_match(&idx.files[i].name) {
                id
            } else {
                continue;
            };
            let g = *buckets.entry(root).or_insert_with(|| {
                let owner = if root == 0 {
                    "其他缓存".into()
                } else {
                    roots.owner(idx, root, portable)
                };
                groups.push(Group {
                    dir: root,
                    owner,
                    kind: CACHE,
                    keywords: "Cache 缓存".into(),
                    files: Vec::new(),
                    protected: true,
                    temp: false,
                });
                groups.len() - 1
            });
            groups[g].files.push(i);
        }
    }
}

pub fn classify(idx: &Index) -> (Vec<Group>, Vec<u8>) {
    let (mut groups, mut allowed) = detect(idx);
    add_windows_caches(idx, &env_path("LOCALAPPDATA"), &mut groups, &mut allowed);
    (groups, allowed)
}

fn detect(idx: &Index) -> (Vec<Group>, Vec<u8>) {
    let roots = Roots::new(idx);
    let now = now();
    let older = older_versions(idx);
    let verified = verified_caches(idx);
    let mut result = Vec::<Group>::new();
    let mut allowed = vec![0; idx.files.len()];
    let downloads = join(&roots.user, "downloads");
    let desktop = join(&roots.user, "desktop");
    let mut bucket = vec![None::<usize>; idx.dirs.len()];
    let mut portable = vec![None; idx.dirs.len()];
    let mut aliases = HashMap::<usize, String>::new();
    for (id, d) in idx.dirs.iter().enumerate() {
        if d.system || (d.bytes == 0 && !roots.temps.iter().any(|r| under(&d.lower, r))) {
            continue;
        }
        let installer_dir = under(&d.lower, &downloads)
            || d.lower == desktop
            || (under(&d.lower, &desktop)
                && re!(r"\\(?:安装包|下载|downloads|installers|setup)$").is_match(&d.lower));
        let mut db = false;
        let mut hashes = 0;
        let mut blocks = 0;
        let mut index = false;
        for i in d.range.clone() {
            let n = &idx.files[i].name;
            if re!(r"\.exe$").is_match(n) && !EXE_SKIP.is_match(n) && d.path.len() > 3 {
                let base = if d.leaf().eq_ignore_ascii_case("bin") {
                    d.parent
                } else {
                    id
                };
                aliases
                    .entry(base)
                    .or_default()
                    .push_str(&format!(" {} ", &n[..n.len() - 4]));
            }
            db |= re!(r"(^manifest-|\.ldb$|\.sst$|^current$)").is_match(n);
            if n.len() >= 16 && HASH_NAME.is_match(n) {
                hashes += 1
            }
            if DATA_FILE.is_match(n) {
                blocks += 1
            }
            index |= re!(r"^index(\.db|\.dat)?$").is_match(n);
        }
        portable[id] = if aliases.contains_key(&id) {
            Some(id)
        } else {
            portable[d.parent]
        };
        let inherited = bucket[d.parent];
        let mut k = kind(d.leaf());
        if d.lower.strip_prefix(&roots.roam) == Some(r"\code\cachedextensionvsixs") {
            k = Some(CACHE);
        }
        if matches!(
            d.lower.rsplit('\\').next(),
            Some("entries" | "content-v2" | "http-v2")
        ) && !re!(r"\\(?:cache2\\entries|_cacache\\content-v2|cache\\http-v2)$")
            .is_match(&d.lower)
        {
            k = None;
        }
        if d.lower == roots.gradle {
            k = Some(GRADLE)
        }
        if older.contains(&id) {
            k = Some(OLD)
        }
        if roots.temps.contains(&d.lower) {
            k = Some(TEMP)
        }
        if d.lower == join(&roots.local, "d3dscache") {
            k = Some(CACHE)
        }
        if d.lower == join(&roots.local, "crashdumps") {
            k = Some("崩溃转储")
        }
        if let Some(p) = inherited {
            let parent: &Group = &result[p];
            if parent.protected
                || parent.kind == GRADLE
                || roots.temps.contains(&idx.dirs[parent.dir].lower)
                || k != Some(LOG)
                || parent.kind == LOG
            {
                k = None
            }
        }
        // Shared cache roots can contain multiple products. Split only on
        // corroborated child names, preserving the original file-level checks.
        if let Some(p) = inherited {
            let parent = &result[p];
            let base = &idx.dirs[parent.dir];
            if parent.kind == CACHE
                && d.parent == parent.dir
                && (base.lower == join(&roots.user, ".cache")
                    || idx.dirs[base.parent].lower == roots.local
                    || idx.dirs[base.parent].lower == roots.roam)
                && roots.products.lookup(d.leaf()).is_some()
                && !generic(d.leaf())
                && k.is_none()
            {
                k = Some(CACHE)
            }
        }
        let add = |out: &mut Vec<Group>, kind: &'static str| {
            let owner = roots.owner(idx, id, &portable);
            let mut keywords = portable[id]
                .and_then(|p| aliases.get(&p))
                .cloned()
                .unwrap_or_default();
            if owner == "飞书" {
                keywords.push_str(" Lark Feishu LarkShell 飞书 Feishu日志 Lark日志 LarkShell日志")
            }
            if kind == GRADLE {
                keywords.push_str(
                    " Android Studio AndroidStudio Gradle缓存 AndroidStudio缓存 依赖缓存 构建缓存 ",
                )
            }
            out.push(Group {
                dir: id,
                owner,
                kind,
                keywords,
                files: vec![],
                temp: roots.temps.contains(&d.lower),
                protected: matches!(kind, DB | "游戏存档" | "历史记录"),
            });
            out.len() - 1
        };
        bucket[id] = k.map(|kind| add(&mut result, kind)).or(inherited);
        let mut loose_rows = HashMap::new();
        let temp = roots.temps.iter().any(|r| under(&d.lower, r));
        let can_manual = !roots.user.is_empty()
            && manual_dir(&d.lower, &roots.user)
            && (temp || (!db && !PRIVATE_LOG.is_match(&d.lower)));
        // Hex shard "db" in a content-addressed store is not a database directory.
        let database = DATABASE_PATH.is_match(&d.lower);
        let npm_shard = database
            && re!(r"\\_cacache\\content-v2\\sha(?:256|512)\\[a-f0-9]{2}\\[a-f0-9]{2}$")
                .is_match(&d.lower);
        let data = [&roots.local, &roots.roam]
            .into_iter()
            .find(|r| under(&d.lower, r));
        let private = data.is_none_or(|r| PRIVATE_AREA.is_match(&d.lower[r.len()..]));
        let signal = index && (blocks > 0 || hashes >= 4) || blocks >= 8;
        let uncertain = hashes >= 16 && hashes * 10 >= d.range.len() * 9 && portable[id].is_some();
        let mut rule_root = id;
        while rule_root > 0
            && !CACHE_LEAF.is_match(&idx.dirs[rule_root].lower)
            && !WEB_CONTAINER.is_match(idx.dirs[rule_root].leaf())
        {
            rule_root = idx.dirs[rule_root].parent
        }
        for i in d.range.clone() {
            let f = &idx.files[i];
            if f.flags & 4 != 0 || (!temp && f.bytes == 0) {
                continue;
            }
            if installer_dir
                && !temp
                && can_manual
                && installer_name(&f.name)
                && f.flags & (BLOCK | 2 | 0x80000000) == 0
                && !DATABASE_PATH.is_match(&d.lower)
            {
                let g = *loose_rows.entry("下载的安装包").or_insert_with(|| {
                    let n = add(&mut result, "下载的安装包");
                    result[n].owner = "安装包".into();
                    result[n].keywords = "安装程序 Setup Installer 下载的安装包".into();
                    n
                });
                result[g].files.push(i);
                allowed[i] = MANUAL;
                continue;
            }
            let log = LOG_NAME.is_match(&f.name)
                || (bucket[id].is_some_and(|g| result[g].kind == LOG) && directory_log(&f.name));
            let mut row = bucket[id];
            if let Some(g) = row {
                if result[g].kind == LOG && !log {
                    // Encrypted SDK log stores sometimes use opaque chunks.
                    // Expose them for review, never as standard cleanup.
                    let root = &idx.dirs[result[g].dir];
                    if !re!(r"\\(?:sdk[_. -]?storage|diagnostics|sdk)\\(?:x?logs?|logfiles)$").is_match(&root.lower)
                        || private_log(d,f,db) || f.flags&2!=0
                        || !re!(r"^(?:[a-z0-9_-]+|.+\.(?:bin|dat|data|chunk|trace|raw|log\d+|[0-9]{1,6}))$").is_match(&f.name)
                        || re!(r"(?i)(?:token|config|key|password|session|secret|account|cookie|profile|settings|credential|manifest|current|lock|journal|^db$)").is_match(&f.name){continue}
                    row = Some(
                        *loose_rows
                            .entry("日志待核对")
                            .or_insert_with(|| add(&mut result, "日志待核对")),
                    );
                }
                if log && !temp && !result[g].protected && !matches!(result[g].kind, LOG | GRADLE) {
                    row = None
                }
            }
            if row.is_none() {
                let mark = if log && private_log(d, f, db) {
                    Some(DB)
                } else if uncertain && HASH_NAME.is_match(&f.name) {
                    Some("待核对数据")
                } else if signal
                    && (data_name(&f.name)
                        || HASH_NAME.is_match(&f.name)
                        || re!(r"^index\.(db|dat)$").is_match(&f.name))
                {
                    Some(CACHE)
                } else {
                    loose(&f.name)
                };
                if let Some(t) = mark {
                    row = Some(*loose_rows.entry(t).or_insert_with(|| add(&mut result, t)))
                }
            }
            let Some(g) = row else { continue };
            let group = &mut result[g];
            if log && !temp && group.kind == LOG && private_log(d, f, db) {
                continue;
            }
            group.files.push(i);
            if group.protected
                || !can_manual
                || f.flags & BLOCK != 0
                || f.name.ends_with(['.', ' '])
                || idx.full(i).encode_utf16().count() > 255
            {
                continue;
            }
            let root = &idx.dirs[group.dir];
            if temp {
                let rel = join(&d.lower[root.lower.len()..], &f.name);
                allowed[i] = if temp_auto(&rel, f, now) {
                    AUTO
                } else {
                    MANUAL
                };
                continue;
            }
            if group.kind == "日志待核对"
                && !re!(r"(?:^|[_.-])(?:logs?|trace|debug|error|sdk)(?:[_.-]|$)|\d{8}")
                    .is_match(&f.name)
            {
                continue;
            }
            if (database && !(npm_shard && re!(r"^[a-f0-9]{60,124}$").is_match(&f.name)))
                || NO_FILE.is_match(&f.name)
                || re!(r"^(?:cookies|login data|web data|history|preferences|local state|bookmarks)$|\.(?:db[0-9]*|sqlite[0-9]*|ldb|sst|mmap)(?:-wal|-shm|-journal)?$").is_match(&f.name)
                || log && (private_log(d, f, db) || f.flags & 2 != 0) {
                continue;
            }
            if group.kind == GRADLE {
                if f.flags & 2 == 0 && gradle_payload(&d.lower[root.lower.len()..], &f.name) {
                    allowed[i] = MANUAL;
                }
                continue;
            }
            // Shared app caches often store content-addressed blobs without
            // an extension. Require a real app parent and an exact cache leaf.
            if group.kind == CACHE
                && group.dir == id
                && !roots.shared.is_empty()
                && idx.dirs[root.parent].parent != root.parent
                && idx.dirs[idx.dirs[root.parent].parent].lower == roots.shared
                && re!(r"^(?:cache|caches)$").is_match(root.leaf())
                && !PRIVATE_AREA.is_match(&d.lower)
                && !DATABASE_PATH.is_match(&d.lower)
                && re!(r"^(?:[a-f0-9]{32}|[a-f0-9]{40}|[a-f0-9]{64})$").is_match(&f.name)
            {
                allowed[i] = OPTIONAL;
                continue;
            }
            allowed[i] = MANUAL;
            if group.kind == CACHE
                && f.modified <= now
                && f.flags & 2 == 0
                && data.is_some_and(|home| {
                    app_cache_payload(
                        d.lower[home.len()..].trim_start_matches('\\'),
                        home == &roots.local,
                        &f.name,
                    )
                })
            {
                allowed[i] = AUTO;
                continue;
            }
            if private || f.modified > now || f.bytes == 0 {
                continue;
            }
            let Some(home) = data else { continue };
            if group.kind == LOG
                && bucket[id] == Some(g)
                && root.parent != 0
                && idx.dirs[root.parent].lower != *home
                && !f.name.to_ascii_lowercase().ends_with(".txt")
            {
                allowed[i] = OPTIONAL;
            } else if root.lower == join(&roots.local, "crashdumps")
                && group.dir == id
                && f.modified <= now - 14 * DAY
                && f.name.to_lowercase().ends_with(".dmp")
            {
                allowed[i] = OPTIONAL;
            } else if root.lower == join(&roots.local, "d3dscache")
                && f.modified <= now - 14 * DAY
                && re!(r"^[a-f0-9-]+\.dxcache$").is_match(&f.name)
            {
                allowed[i] = OPTIONAL;
            } else if rule_root > 0 && group.kind == CACHE {
                let r = &idx.dirs[rule_root];
                if let Some(rel) = r
                    .lower
                    .strip_prefix(home)
                    .and_then(|s| s.strip_prefix('\\'))
                {
                    let part = join(&d.lower[r.lower.len()..], &f.name.to_ascii_lowercase());
                    allowed[i] = cache_rule(
                        idx,
                        rule_root,
                        rel,
                        part.trim_start_matches('\\'),
                        f,
                        now,
                        verified.contains(&rule_root),
                    );
                }
            }
        }
    }
    // A shared log folder may contain files from several unrelated programs.
    // Repartition only after classification so attribution cannot unlock a file.
    let mut split = HashMap::<(usize, String), usize>::new();
    for g in 0..result.len() {
        let dir = result[g].dir;
        let d = &idx.dirs[dir];
        if result[g].temp
            || result[g].protected
            || !matches!(result[g].kind, CACHE | LOG | "崩溃转储" | TEMP)
            || !(d.lower == roots.local
                || d.lower == roots.roam
                || d.lower == roots.shared
                || d.lower == roots.user
                || d.lower == join(&roots.local, "crashdumps")
                || d.lower == join(&roots.user, ".cache")
                || d.lower
                    .split('\\')
                    .any(|p| matches!(p, "shared" | "common" | "sharedcache"))
                || [&roots.local, &roots.roam, &roots.shared].contains(&&idx.dirs[d.parent].lower)
                    && kind(d.leaf()).is_some())
        {
            continue;
        }
        for i in std::mem::take(&mut result[g].files) {
            let owner = roots.products.file_owner(&idx.files[i].name);
            if let Some(name) = owner.filter(|n| *n != result[g].owner) {
                let dest = *split.entry((g, name.into())).or_insert_with(|| {
                    result.push(Group {
                        dir,
                        kind: result[g].kind,
                        owner: name.into(),
                        keywords: String::new(),
                        files: vec![],
                        temp: false,
                        protected: false,
                    });
                    result.len() - 1
                });
                result[dest].files.push(i)
            } else {
                result[g].files.push(i)
            }
        }
    }
    result.retain(|g| !g.files.is_empty());
    collect_cache_evidence(idx, &roots, &portable, &mut result, &allowed);
    (result, allowed)
}

#[cfg(test)]
mod tests {
    use super::*;
    // Simulated directories use known-folder prefixes, without writing any application data.
    fn fixture(entries: &[(&str, &[&str])]) -> Index {
        fixture_at("LOCALAPPDATA", entries)
    }
    fn fixture_at(base: &str, entries: &[(&str, &[&str])]) -> Index {
        let local = env_path(base);
        let mut idx = Index::default();
        idx.dirs.push(Dir::new("C:\\".into(), 0, false));
        idx.dirs.push(Dir::new(local, 0, false));
        idx.dirs[0].children.push(1);
        for &(rel, names) in entries {
            let mut dir = 1;
            for part in rel.split('\\') {
                let child = idx.dirs[dir]
                    .children
                    .iter()
                    .copied()
                    .find(|&id| idx.dirs[id].leaf() == part);
                dir = child.unwrap_or_else(|| {
                    let id = idx.dirs.len();
                    idx.dirs
                        .push(Dir::new(join(&idx.dirs[dir].path, part), dir, false));
                    idx.dirs[dir].children.push(id);
                    if dir == 1 {
                        idx.data.push(id)
                    }
                    id
                });
                idx.dirs[dir].bytes += names.len() as u64;
            }
            let start = idx.files.len();
            for &name in names {
                idx.files.push(File {
                    name: name.into(),
                    dir,
                    bytes: 1,
                    created: now() - 10 * DAY,
                    modified: now() - 10 * DAY,
                    flags: 0,
                });
            }
            idx.dirs[dir].range = start..idx.files.len();
        }
        idx
    }
    #[test]
    fn cache_report_splits_files_and_respects_privacy() {
        let mut idx = fixture(&[
            (r"Example\GPUCache", &["index", "data_0", "Cookies", "family.jpg", "opaque.bin"]),
            (r"Example\Cache\Cache_Data", &["0123456789abcdef_0", "Login Data-journal"]),
            (r"Example\Local Storage\leveldb", &["000123.ldb"]),
            (r"Example\Attachments\GPUCache", &["data_0"]),
            (r"Example\Network", &["Cookies-wal", "unrelated.bin"]),
            (r"Temp\Cache", &["session.sqlite", "draft.pdf"]),
            (r"Microsoft\Windows\Explorer", &["thumbcache_256.db", "iconcache_256.db"]),
        ]);
        (idx.groups, idx.allowed) = classify(&idx);
        crate::review::prepare(&mut idx);
        let permissions = idx.allowed.clone();
        let mut categories = vec![""; idx.files.len()];
        for row in cache::analyze(&mut idx) {
            assert!(!row.reason.is_empty());
            for i in row.files {
                assert_eq!(categories[i], "");
                categories[i] = row.category;
                assert_eq!(idx.allowed[i] != 0, permissions[i] != 0);
                assert!(idx.allowed[i] <= permissions[i] || permissions[i] == OPTIONAL);
            }
        }
        let personal = "个人文件和存档";
        let account = "账号和登录信息";
        let gpu = "图形和游戏缓存";
        assert_eq!(categories, [
            gpu, gpu, account, personal, "未识别的文件", "网页内容缓存", account,
            "网站数据和离线内容", personal, account, "", account, personal, "图标和缩略图", "图标和缩略图"
        ]);
    }

    #[test]
    fn only_disposable_browser_data_is_recommended() {
        let mut idx = fixture(&[
            (r"Google\Chrome\User Data", &["Local State"]),
            (r"Google\Chrome\User Data\Default", &["Preferences", "Login Data", "Bookmarks", "History"]),
            (r"Google\Chrome\User Data\Default\Cache\Cache_Data", &["index", "0123456789abcdef_0", "Cookies", "family.jpg", "unknown.bin"]),
            (r"Google\Chrome\User Data\Default\Code Cache\js", &["0123456789abcdef_0"]),
            (r"Google\Chrome\User Data\Default\GPUCache", &["index", "data_0"]),
            (r"Google\Chrome\User Data\Default\Network", &["Cookies"]),
            (r"Google\Chrome\User Data\Default\Service Worker\CacheStorage\Cache", &["index", "data_0"]),
            (r"Google\Chrome\User Data\Default\Local Storage\leveldb", &["000123.ldb"]),
            (r"Google\Chrome\User Data\Default\IndexedDB", &["index"]),
            (r"Google\Chrome\User Data\Default\Extensions\id\Cache", &["index", "data_0"]),
            (r"Google\Chrome\User Data\Default\Local Extension Settings\id", &["config"]),
            (r"Temp", &["setup.exe", "work.pdf", "recent.tmp", "old.tmp"]),
            (r"Google\Chrome\User Data\Profile 3\Storage\ext\id\def\Cache", &["index", "data_0"]),
            (r"Google\Chrome\User Data\Default\Shared Dictionary\cache", &["index", "data_0"]),
            (r"Google\Chrome\User Data\Profile 1\Cache\Cache_Data", &["index", "0123456789abcdef_0"]),
            (r"Example\Default\Partitions\app\Shared Dictionary\cache", &["index", "data_0"]),
        ]);
        idx.files[23].modified = now();
        (idx.groups, idx.allowed) = classify(&idx);
        crate::review::prepare(&mut idx);
        let before = idx.allowed.clone();
        cache::analyze(&mut idx);
        let cleanable: Vec<_> = (0..idx.files.len()).filter(|&i| idx.allowed[i] >= OPTIONAL).collect();
        assert_eq!(cleanable, [5, 6, 10, 11, 12, 24, 29, 30]);
        assert!(cleanable.iter().all(|&i| idx.allowed[i] == AUTO));
        assert_eq!(&idx.allowed[7..10], &[MANUAL; 3]);
        for i in [2, 7, 13, 14, 15, 16, 17, 18, 19, 20, 25, 26, 27, 28, 31, 32] {
            assert_eq!(idx.allowed[i], before[i].min(MANUAL), "{}", idx.full(i));
        }
    }

    #[test]
    fn runtime_under_dot_cache_is_never_recommended() {
        let mut idx = fixture_at("USERPROFILE", &[
            (r".cache\codex-runtimes\codex-primary-runtime", &["node.exe", "lib.dll", "payload.bin"]),
            (r".cache\mongodb-binaries", &["mongod.exe"]),
        ]);
        (idx.groups, idx.allowed) = classify(&idx);
        crate::review::prepare(&mut idx);
        let rows = cache::analyze(&mut idx);
        assert!(rows.iter().any(|r| r.category == "软件运行文件"));
        assert!(idx.allowed.iter().all(|&n| n <= MANUAL));
    }

    #[test]
    fn npm_downloads_are_safe_but_other_files_stay_separate() {
        let hash = "a".repeat(124);
        let mut idx = fixture(&[
            (r"npm-cache\_cacache\content-v2\sha512\db\01", &[&hash, "Cookies", "draft.pdf"]),
            (r"npm-cache\_logs", &["2026-12-16T11_15_57_686Z-eresolve-report.txt", "notes.txt"]),
        ]);
        (idx.groups, idx.allowed) = classify(&idx);
        crate::review::prepare(&mut idx);
        let rows = cache::analyze(&mut idx);
        let npm = rows.iter().find(|r| r.files.contains(&0)).unwrap();
        assert_eq!(npm.files, [0]);
        assert!(npm.reason.contains("不影响已安装的软件和插件"));
        assert_eq!(idx.allowed[0], AUTO);
        assert!(rows.iter().any(|r| r.files == [3] && r.category == "安装日志"));
        for id in [1, 2, 4] {
            let item = rows.iter().find(|r| r.files.contains(&id)).unwrap();
            assert_ne!(item.category, npm.category);
            assert!(idx.allowed[id] <= MANUAL);
        }
    }

    #[test]
    fn logs_of_unregistered_apps_and_private_data() {
        let idx = fixture(&[
            (
                r"ExampleMessenger\log",
                &[
                    "day.xlog",
                    "app.log.2.gz",
                    "123456.log",
                    "chat.db",
                    "settings.ini",
                ],
            ),
            (r"SecondClient\RuntimeLogs", &["debug.log"]),
            (r"Another\Messages\Logs", &["history.log"]),
            (
                r"Another\Cache",
                &["session.sqlite", "private.db-wal", "Cookies"],
            ),
            (
                r"Another\Cache\LevelDB",
                &["000001.log", "CURRENT", "000002.ldb"],
            ),
        ]);
        let (groups, levels) = detect(&idx);
        assert_eq!(
            levels,
            [OPTIONAL, OPTIONAL, 0, 0, 0, OPTIONAL, 0, 0, 0, 0, 0, 0, 0]
        );
        for owner in ["ExampleMessenger", "SecondClient"] {
            assert!(groups.iter().any(|g| g.owner == owner && g.kind == LOG));
        }
    }
    #[test]
    fn cache_inventory_scans_nested_unregistered_and_protected_paths() {
        let mut idx = fixture(&[
            (
                r"AnyProduct\other\CaChE\shard",
                &["opaque", "index.db", "p.cache"],
            ),
            (r"AnyProduct\other", &["cache.bin", "report.txt"]),
            (r"NewVendor\caches", &["chunk"]),
            (r"System\cache", &["runtime.dll"]),
        ]);
        idx.dirs[idx.files[6].dir].system = true;
        let (groups, levels) = classify(&idx);
        let mut ids = groups
            .iter()
            .filter(|g| g.kind == CACHE)
            .flat_map(|g| g.files.iter().copied())
            .collect::<Vec<_>>();
        ids.sort();
        assert_eq!(ids, [0, 1, 2, 3, 5, 6]);
        for i in [1, 3, 6] {
            assert_eq!(levels[i], 0);
        }
    }
    #[test]
    fn shared_content_cache_without_extensions() {
        let hash = "a".repeat(64);
        let idx = fixture_at(
            "ProgramData",
            &[
                (r"Example\cache", &[&hash, "settings.db", "other.txt"]),
                (r"Product\Cache", &[&hash]),
                (r"Product\Cache\IndexedDB", &[&hash]),
            ],
        );
        assert_eq!(classify(&idx).1, [OPTIONAL, 0, MANUAL, OPTIONAL, 0]);
    }
    #[test]
    fn downloaded_installers_need_review() {
        let idx = fixture_at(
            "USERPROFILE",
            &[
                (
                    r"Downloads\tools",
                    &[
                        "TestSetup.exe",
                        "Example.msi",
                        "client.exe",
                        "uninstaller.exe",
                        "file.msixbundle",
                    ],
                ),
                (r"Desktop", &["install.exe", "App.appx"]),
                (r"Desktop\work\project", &["Tool-Setup.exe"]),
                (r"Downloads\DriverStore", &["TestSetup.exe"]),
            ],
        );
        assert_eq!(
            classify(&idx).1,
            [MANUAL, MANUAL, 0, 0, MANUAL, MANUAL, MANUAL, 0, 0]
        );
    }
    #[test]
    fn version_inventory_uses_numeric_order() {
        let idx = fixture(&[
            (r"Microsoft\Edge\Application\99.0.0.1", &["old.dll"]),
            (r"Microsoft\Edge\Application\100.0.0.1", &["new.dll"]),
            (r"Microsoft\EdgeCore\Optimized", &["shared.dll"]),
            (r"Microsoft\EdgeWebView\Application\98.0.0.1", &["live.dll"]),
        ]);
        let items = edge_versions(&idx, &env_path("LOCALAPPDATA"));
        assert_eq!(items.len(), 3);
        assert!(items[0].2 && !items[1].2 && !items[2].2);
    }
    #[test]
    fn temp_scope_and_age() {
        let mut idx = fixture(&[
            (
                r"Temp\scratch",
                &["old.tmp", "setup.exe", "new.tmp", "unnamed", "locked.tmp"],
            ),
            (r"Temp\recovery", &["data.tmp"]),
            (r"Client\Temp", &["setup.exe", "old.tmp"]),
        ]);
        idx.files[2].created = now();
        idx.files[4].flags = 1;
        assert_eq!(
            classify(&idx).1,
            [AUTO, MANUAL, MANUAL, MANUAL, 0, 0, 0, MANUAL]
        );
    }
    #[test]
    fn windows_caches_are_narrow_disjoint_and_optional() {
        const SHADER: &str = "01234567-89ab-cdef-0123-456789abcdef.dxcache";
        let mut idx = fixture(&[
            (
                r"D3DSCache\0123456789abcdef",
                &[SHADER, "other.dxcache", "personal.txt"],
            ),
            (
                r"Microsoft\Windows\Explorer",
                &[
                    "thumbcache_256.db",
                    "iconcache_16.db",
                    "thumbcache_idx.db",
                    "other.db",
                    "thumbcache_32.db",
                    "thumbcache_64.db",
                ],
            ),
            (r"D3DSCache\Documents", &[SHADER]),
            (r"Microsoft\Windows\Other", &["thumbcache_256.db"]),
        ]);
        idx.dirs[idx.files[3].dir].system = true;
        idx.files[7].modified = now();
        idx.files[8].flags = 0x400;
        let (groups, levels) = classify(&idx);
        assert_eq!(
            levels,
            [
                OPTIONAL, MANUAL, MANUAL, OPTIONAL, OPTIONAL, 0, 0, OPTIONAL, 0, MANUAL, 0
            ]
        );
        for i in [0, 3, 4, 7] {
            let owners = groups
                .iter()
                .filter(|g| g.files.contains(&i))
                .map(|g| g.owner.as_str())
                .collect::<Vec<_>>();
            assert_eq!(owners, ["Windows"]);
        }
        idx.allowed = levels;
        assert!(!idx.protected(3));
        assert!(idx.protected(5));
    }
    #[test]
    fn classification_preserves_temp_logs_recent_cache_and_review() {
        let mut idx = fixture(&[
            (
                r"Example\Cache",
                &[
                    "index", "data_0", "f_000001", "f_000002", "f_000003", "test.txt",
                ],
            ),
            (r"Temp", &["install.exe", "loose.tmp", "test.docx"]),
            (r"Example\logs", &["old.log"]),
            (r"Windows\Installer", &["f_000004"]),
        ]);
        idx.files[3].modified = now();
        idx.files[4].flags = 0x400;
        let (_, levels) = classify(&idx);
        assert_eq!(levels[2], OPTIONAL);
        assert_eq!(levels[3], OPTIONAL);
        assert_eq!(levels[4], 0);
        assert_eq!(levels[5], MANUAL);
        assert_eq!(&levels[6..9], &[MANUAL, AUTO, MANUAL]);
        assert_eq!(levels[9], OPTIONAL);
        assert_eq!(levels[10], 0);
        idx.dirs[idx.files[2].dir].system = true;
        assert!(classify(&idx).1[..6].iter().all(|&n| n == 0));
    }
    #[test]
    fn recommended_app_caches_are_scoped() {
        let hash = "a".repeat(124);
        let idx = fixture(&[
            (
                r"Yarn\Cache\v6\npm-lib-1-integrity\node_modules\lib",
                &[".yarn-tarball.tgz", "package.json"],
            ),
            (r"npm-cache\_cacache\content-v2\sha512\db\01", &[&hash]),
            (r"pip\Cache\http-v2\a\b\c\d\e", &[&"b".repeat(56)]),
            (
                r"Steam\htmlcache\Default\Cache\Cache_Data",
                &["data_0", "Cookies"],
            ),
            (
                r"EpicGamesLauncher\Saved\webcache_4430\Default\Code Cache\js",
                &["0123456789abcdef_0"],
            ),
            (r"Battle.net\BrowserCaches\common\GPUCache", &["data_1"]),
            (
                r"Other\Steam\htmlcache\Default\Cache\Cache_Data",
                &["data_0"],
            ),
        ]);
        let (_, levels) = classify(&idx);
        assert_eq!(
            levels.iter().map(|&v| v == AUTO).collect::<Vec<_>>(),
            [true, false, true, true, true, false, true, true, false]
        );
        let idx = fixture_at(
            "APPDATA",
            &[
                (
                    r"Code\CachedExtensionVSIXs",
                    &["sample.plugin-1.0.0", "settings.json"],
                ),
                (r"Code\Cache\Cache_Data", &["data_0"]),
                (r"Steam\htmlcache\Default\Cache\Cache_Data", &["data_0"]),
            ],
        );
        let (_, levels) = classify(&idx);
        assert_eq!(
            levels.iter().map(|&v| v == AUTO).collect::<Vec<_>>(),
            [true, false, true, false]
        );
    }
    #[test]
    fn verified_cache_uses_layout_and_evidence() {
        let idx = fixture(&[
            (r"Client\config\x\Code Cache\js", &["index", "data_0"]),
            (r"Client\config\x\Code Cache\wasm", &["index", "notes.txt"]),
            (r"Client\config\x\Cache", &["index", "data_1"]),
            (r"Client\config\x\Cache\index-dir", &["the-real-index"]),
            (r"Client\config\y\Cache", &["index"]),
            (r"Client\entries", &["notes.txt"]),
            (
                r"Tool\_cacache\content-v2\sha512\db\01",
                &[
                    "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                    "store.sqlite",
                ],
            ),
        ]);
        assert_eq!(
            detect(&idx).1,
            [
                OPTIONAL, OPTIONAL, OPTIONAL, MANUAL, OPTIONAL, OPTIONAL, OPTIONAL, MANUAL, 0,
                OPTIONAL, 0
            ]
        );
    }

    #[test]
    fn system_and_personal_boundaries() {
        let user = env_path("USERPROFILE");
        for dir in [
            r"C:\Windows\Temp",
            r"C:\$Recycle.Bin",
            r"C:\Program Files\WindowsApps",
            r"C:\Other\..\Cache",
            r"D:\Apps\Cache",
            r"C:\Other\Credentials",
            r"C:\Other\Saved Games",
        ] {
            assert!(!manual_dir(&dir.to_lowercase(), &user), "{dir}");
        }
        let idx = fixture(&[
            (
                r"未知软件\Cache",
                &["app.dll", "file.exe", "info.sys", "job.ps1", "a.reg"],
            ),
            (r"未知软件\Saves", &["save.tmp"]),
            (r"未知软件\Temp", &["installer.exe"]),
            (
                r"Temp\scratch",
                &[
                    "a.exe",
                    "a.dll",
                    "file",
                    "file.db",
                    "active.log",
                    "notes.pdf",
                    "draft.docx.tmp",
                ],
            ),
            (r"未知软件\Logs", &["client.xlog"]),
        ]);
        let (groups, levels) = detect(&idx);
        assert!(groups.iter().any(|g| g.protected && g.kind == "游戏存档"));
        assert_eq!(&levels[..7], &[0; 7]);
        assert_eq!(&levels[7..14], &[MANUAL; 7]);
        assert_eq!(levels[14], OPTIONAL);
    }

    #[test]
    fn sdk_logs_are_grouped_without_confusing_data_with_logs() {
        let idx = fixture_at(
            "APPDATA",
            &[
                (
                    r"LarkShell\sdk_storage\log",
                    &[
                        "app.log",
                        "client.log.2026-12-15.zip",
                        "sdk.blog",
                        "app.log.zstd",
                        "account.db",
                        "settings.json",
                        "profile.zip",
                        "000001.log",
                    ],
                ),
                (r"LarkShell\sdk_storage\log\archive", &["client.xlog.4.gz"]),
                (r"LarkShell\sdk_storage\log\messages", &["chat.log"]),
                (
                    r"LarkShell\sdk_storage\log\leveldb",
                    &["000001.log", "CURRENT"],
                ),
                (
                    r"ExampleMessenger\sdk_storage\log",
                    &["example.alog", "data.db"],
                ),
                (r"ExampleMessenger\Other\Cache", &["test.cache"]),
            ],
        );
        let (groups, levels) = detect(&idx);
        let f = groups
            .iter()
            .find(|g| g.owner == "飞书" && g.kind == LOG)
            .unwrap();
        assert_eq!(f.files, [0, 1, 2, 3, 8]);
        assert!(f.keywords.contains("LarkShell"));
        assert!(
            groups
                .iter()
                .any(|g| g.owner == "ExampleMessenger" && g.files == [12])
        );
        assert_eq!(
            &levels[..14],
            &[
                OPTIONAL, OPTIONAL, OPTIONAL, OPTIONAL, 0, 0, 0, 0, OPTIONAL, 0, 0, 0, OPTIONAL, 0
            ]
        );
        let local = fixture(&[
            (r"aha_doctor\Feishu\log", &["run.log"]),
            (r"Feishu\User Data\Cache", &["index", "data_0"]),
        ]);
        assert_eq!(
            classify(&local)
                .0
                .iter()
                .filter(|g| g.owner == "飞书")
                .count(),
            2
        );
    }
    #[test]
    fn user_build_cache_and_other_tools() {
        let idx = fixture_at(
            "USERPROFILE",
            &[
                (r".gradle\caches", &["CACHEDIR.TAG", "notes.txt"]),
                (
                    r".gradle\caches\modules-2\files-2.1\vendor\name\1.0\hash",
                    &["name.jar", "name.pom", "name.lock", "config.properties"],
                ),
                (r".gradle\caches\jars-9\abc", &["dep.jar"]),
                (
                    r".gradle\caches\8.14.3\transforms\hash",
                    &["result.bin", "driver.dll"],
                ),
                (
                    r".gradle\caches\journal-1",
                    &["file-access.bin", "journal.lock"],
                ),
                (r".gradle\caches\9.6.0\fileHashes", &["fileHashes.bin"]),
                (r".gradle", &["gradle.properties"]),
                (r".AnotherTool\caches", &["download.bin"]),
            ],
        );
        let (groups, levels) = detect(&idx);
        let g = groups.iter().find(|g| g.kind == GRADLE).unwrap();
        assert_eq!(g.owner, "Gradle");
        assert!(g.keywords.contains("Android Studio"));
        assert_eq!(g.files.len(), 12);
        assert!(groups.iter().any(|g| g.owner == "AnotherTool"));
        assert_eq!(
            levels,
            [
                0, 0, MANUAL, MANUAL, 0, 0, MANUAL, MANUAL, 0, 0, 0, 0, 0, MANUAL
            ]
        );
    }
    #[test]
    fn version_and_generic_names_are_not_software() {
        let idx = fixture_at(
            "ProgramFiles",
            &[
                (
                    r"Maker\First\Application\1.2.3",
                    &["client.exe", "data.bin"],
                ),
                (r"Maker\First\Application\2.0.0", &["client.exe"]),
                (
                    r"Maker\Second\Application\1.2.3",
                    &["client.exe", "data.bin"],
                ),
                (r"Maker\Second\Application\2.0.0", &["client.exe"]),
                (r"Example\Components\Data", &["process.dmp"]),
            ],
        );
        let groups = detect(&idx).0;
        for owner in ["Maker First", "Maker Second", "Example"] {
            assert!(groups.iter().any(|g| g.owner == owner), "{owner}")
        }
    }

    #[test]
    fn unrelated_folders_and_mixed_logs_use_registered_identity() {
        let mut idx = fixture(&[
            (r"Vendor\Tool\bin", &["SpecialAgent.exe"]),
            (r"OtherCompany\SpecialAgent-cache", &["data_0", "index"]),
            (
                r"Shared\Logs",
                &[
                    "SpecialAgent-20261111.log",
                    "SecondClient.log",
                    "common.log",
                ],
            ),
            (r"Cache\SpecialAgent", &["data_0"]),
        ]);
        idx.apps.push(inventory::App {
            name: "工具甲".into(),
            path: join(&env_path("LOCALAPPDATA"), r"Vendor\Tool"),
            registry: 1,
            ..Default::default()
        });
        idx.apps.push(inventory::App {
            name: "工具乙".into(),
            icon: r"C:\Example\SecondClient.exe".into(),
            registry: 2,
            ..Default::default()
        });
        let (groups, levels) = detect(&idx);
        let ids = |owner: &str| {
            groups
                .iter()
                .filter(|g| g.owner == owner)
                .flat_map(|g| g.files.iter().copied())
                .collect::<HashSet<_>>()
        };
        assert_eq!(ids("工具甲"), HashSet::from([1, 2, 3, 6]));
        assert_eq!(ids("工具乙"), HashSet::from([4]));
        assert_eq!(levels[3..6], [OPTIONAL; 3]);
        assert_eq!(groups.iter().map(|g| g.files.len()).sum::<usize>(), 6);
    }

    #[test]
    fn sdk_opaque_chunks_protected_separately() {
        let idx = fixture_at(
            "APPDATA",
            &[(
                r"AnotherChat\sdk_storage\log",
                &[
                    "SDK-20261010.bin",
                    "opaque.dat",
                    "token.dat",
                    "login.db",
                    "chat.txt",
                    "config.json",
                ],
            )],
        );
        let (groups, levels) = detect(&idx);
        let audit = groups.iter().find(|g| g.kind == "日志待核对").unwrap();
        assert_eq!(audit.files, [0, 1]);
        assert_eq!(levels, [MANUAL, 0, 0, 0, 0, 0]);
    }

    #[test]
    fn portable_identity_and_ambiguous_stems() {
        let idx = fixture(&[
            (r"Shared\Logs", &["QuietAgent.log", "AmbiguousAgent.log"]),
            (r"PortableExample", &["QuietAgent.exe"]),
            (r"FirstPortable", &["AmbiguousAgent.exe"]),
            (r"FirstPortable\Cache", &["test.cache"]),
            (r"PortableExample\Cache", &["test.cache"]),
            (r"AnotherPortable", &["AmbiguousAgent.exe"]),
            (r"AnotherPortable\Cache", &["test.cache"]),
        ]);
        let groups = detect(&idx).0;
        assert!(
            groups
                .iter()
                .any(|g| g.files.contains(&0) && g.owner == "PortableExample")
        );
        assert!(
            groups
                .iter()
                .any(|g| g.files.contains(&1) && g.owner == "Shared")
        );
    }
}
