//! File purpose and impact. Only previously eligible files can enter quick cleanup.
use super::*;

pub(crate) struct Match {
    pub dir: usize,
    pub owner: String,
    pub category: &'static str,
    pub reason: &'static str,
    pub files: Vec<usize>,
}

const PERSONAL: &str = "个人文件和存档";
const ACCOUNT: &str = "账号和登录信息";
const SITE: &str = "网站数据和离线内容";
const PLUGIN: &str = "插件和插件设置";
const RUNTIME: &str = "软件运行文件";
const UNKNOWN: &str = "未识别的文件";
const WEB: &str = "网页内容缓存";
const SCRIPT: &str = "网页脚本缓存";
const GRAPHICS: &str = "图形和游戏缓存";
const DOWNLOAD: &str = "软件和插件下载缓存";
const PREVIEW: &str = "图标和缩略图";
type Finding = (&'static str, &'static str);

fn private_store(path: &str) -> Option<Finding> {
    if re!(r"\\(?:storage\\ext|extensions|extension state|local extension settings|sync extension settings|managed extension settings|extension rules|extension cookies)(?:\\|$)").is_match(path) {
        Some((PLUGIN, "建议保留。删除后插件或设置会丢失。"))
    } else if re!(r"\\(?:indexeddb|local storage|session storage|cachestorage|service worker|storage\\default|file system|webstorage|sharedstorage)(?:\\|$)").is_match(path) {
        Some((SITE, "默认保留。删除会清掉网站的本地数据，离线内容或登录状态会丢失。"))
    } else if re!(r"\\(?:chats?|chat[ _-]?(?:logs?|history)|messages?|msg|attachments?|filestorage|file[ _-]?recv|聊天记录|附件)(?:\\|$)").is_match(path) {
        Some((PERSONAL, "默认保留。删除会丢失本机的聊天记录或附件。"))
    } else if re!(r"\\(?:sessions?|cookies|credentials|wallet|vault|accounts?)(?:\\|$)").is_match(path) {
        Some((ACCOUNT, "默认保留。删除会影响登录或上次打开的页面恢复。"))
    } else {
        None
    }
}

fn private_file(name: &str) -> Option<Finding> {
    if re!(r"^(?:cookies?|login data(?: for account)?|web data|logins\.json|key4\.db|(?:access[ _-]?|refresh[ _-]?)?tokens?|credentials?|accounts?|sessions?|sessionstore(?:\.jsonlz4)?)(?:[._-](?:db|json|dat|cache|sqlite|journal|wal|shm|bak|tmp))*$").is_match(name) {
        Some((ACCOUNT, "默认保留。删除会清掉对应的登录信息、密码或自动填表数据。"))
    } else if re!(r"^(?:history|bookmarks|favicons|top sites|visited links|places\.sqlite|formhistory\.sqlite)(?:[._-](?:db|json|cache|journal|wal|shm|bak))*$").is_match(name) {
        Some((PERSONAL, "默认保留。删除会丢失对应的浏览记录、书签或表单数据。"))
    } else {
        None
    }
}

// Chromium also nests Cache folders inside extension and offline stores.
// Only accept known cache roots directly under a browser profile.
fn browser_data(path: &str) -> bool {
    if re!(r"\\(?:storage|shared dictionary)(?:\\|$)").is_match(path) {
        return true;
    }
    let Some((_, relative)) = path.rsplit_once(r"\user data\") else {
        return false;
    };
    !re!(r"^(?:(?:default|profile \d+|guest profile|system profile)\\)?(?:cache(?:\\cache_data)?|code cache\\(?:js|wasm)|(?:gpu|shader|grshader|graphitedawn|dawn)cache)(?:\\index-dir)?$").is_match(relative)
}

fn runtime(path: &str) -> bool {
    re!(r"\\\.cache\\(?:codex-runtimes|mongodb-binaries|ms-playwright|puppeteer|huggingface|torch)(?:\\|$)").is_match(path)
}

fn identify(
    idx: &Index,
    i: usize,
    kind: &str,
    homes: [&str; 2],
    blocks: &mut HashMap<usize, bool>,
) -> Finding {
    let f = &idx.files[i];
    let d = &idx.dirs[f.dir];
    let path = &d.lower;
    let name = &f.name;
    if runtime(path) {
        return (RUNTIME, "建议保留。删除运行组件会影响启动或离线使用。");
    }
    if let Some(reason) = private_store(path).or_else(|| private_file(name)) {
        return reason;
    }
    if browser_data(path) {
        return (SITE, "建议保留。删除会影响浏览器设置或网站数据。");
    }
    match kind {
        "缩略图缓存" | "图标缓存" => return (PREVIEW, "可以清理。只删除预览小图，不影响原文件和照片。"),
        "DirectX 缓存" => return (GRAPHICS, "可以清理。不影响游戏存档，首次加载会慢一些。"),
        "安装包缓存" => return ("安装和修复文件", "建议保留。软件更新、修复和卸载时要用。"),
        _ => {}
    }
    if re!(r"\.(?:docx?|xlsx?|pptx?|pdf|jpe?g|png|heic|mov|mp4|amr|wav)(?:\.(?:cache|tmp))?$").is_match(name)
        || re!(r"\\(?:history|backups?|autosave|drafts?|saved games|savegames?|saves|存档|草稿)(?:\\|$)").is_match(path)
    {
        return (PERSONAL, "默认保留。删除会丢失对应的文档、照片、音视频或存档。");
    }
    if f.flags & 0x80001400 != 0 {
        return (UNKNOWN, "建议保留。文件信息不完整。");
    }
    let relative = homes
        .into_iter()
        .filter(|home| !home.is_empty())
        .find_map(|home| {
            path.strip_prefix(home)?
                .strip_prefix('\\')
                .map(|p| (p, home == homes[0]))
        });
    if relative == Some((r"npm-cache\_logs", true))
        && re!(r"^\d{4}-\d\d-\d\dt\d\d_\d\d_\d\d_\d{3}z-(?:debug-\d+\.log|eresolve-report\.txt)$").is_match(name)
    {
        return ("安装日志", "可以清理。不影响软件使用，删除后会失去安装日志。");
    }
    if relative.is_some_and(|(p, local)| {
        (p.starts_with("pip\\")
            || p.starts_with("npm-cache\\")
            || p.starts_with("yarn\\")
            || p == r"code\cachedextensionvsixs")
            && app_cache_payload(p, local, name)
    }) {
        return (DOWNLOAD, "可以清理。不影响已安装的软件和插件。");
    }
    if relative.is_some()
        && re!(r"\\(?:dxcache|glcache|vkcache)$").is_match(path)
        && re!(r"^[a-f0-9]{8,64}\.(?:nvph|dxcache|glcache|bin|toc)$").is_match(name)
    {
        return (GRAPHICS, "可以清理。不影响游戏存档，首次加载会慢一些。");
    }
    if relative.is_some()
        && re!(r"\\profiles\\[^\\]+\\cache2\\entries$").is_match(path)
        && re!(r"^[a-f0-9]{40}$").is_match(name)
    {
        return (WEB, "可以清理。只删除网页副本，不影响登录和密码。");
    }
    let block = DATA_FILE.is_match(name)
        || name.eq_ignore_ascii_case("index")
        || (path.ends_with("\\index-dir") && name.eq_ignore_ascii_case("the-real-index"));
    let base = path.strip_suffix("\\index-dir").unwrap_or(path);
    if block && relative.is_some() {
        if re!(r"\\(?:gpu|shader|grshader|graphitedawn|dawn)cache$").is_match(base) {
            return (GRAPHICS, "可以清理。不影响游戏存档，首次加载会慢一些。");
        }
        if re!(r"\\code cache\\(?:js|wasm)$").is_match(base) {
            return (SCRIPT, "可以清理。网页脚本会重新生成，不影响登录和插件。");
        }
        if base.ends_with(r"\cache\cache_data")
            || (base.ends_with("\\cache")
                && *blocks.entry(f.dir).or_insert_with(|| chromium(idx, f.dir)))
        {
            return (WEB, "可以清理。只删除网页副本，不影响登录和密码。");
        }
    }
    if relative.is_some_and(|(p, local)| app_cache_payload(p, local, name)) {
        return (SCRIPT, "可以清理。网页脚本会重新生成，不影响登录和插件。");
    }
    (UNKNOWN, "建议保留。仅凭文件名和路径无法确认用途。")
}

// A file must pass both the original eligibility checks and a purpose check.
// Keep the existing manual scope. A recommendation must never grant or revoke deletion rights.
fn apply_policy(idx: &mut Index, rows: &[Match]) {
    for row in rows {
        let safe = matches!(row.category, WEB | SCRIPT | GRAPHICS | PREVIEW | DOWNLOAD);
        for &i in &row.files {
            if idx.allowed[i] >= OPTIONAL {
                idx.allowed[i] = if safe { AUTO } else { MANUAL };
            }
        }
    }
    // A diagnostic log or Temp file can also live inside an application store.
    for g in &idx.groups {
        for &i in &g.files {
            if idx.allowed[i] < OPTIONAL {
                continue;
            }
            let f = &idx.files[i];
            let path = &idx.dirs[f.dir].lower;
            if runtime(path) || browser_data(path) || private_store(path).is_some() || private_file(&f.name).is_some() {
                idx.allowed[i] = MANUAL;
            }
        }
    }
}

pub(crate) fn analyze(idx: &mut Index) -> Vec<Match> {
    let local = env_path("LOCALAPPDATA");
    let roam = env_path("APPDATA");
    let mut seen = vec![false; idx.files.len()];
    let homes = [local.as_str(), roam.as_str()];
    let mut blocks = HashMap::new();
    let mut rows = Vec::new();
    let mut add = |dir: usize, owner: &str, buckets: HashMap<Finding, Vec<usize>>| {
        for ((category, reason), files) in buckets {
            rows.push(Match {
                dir,
                owner: owner.into(),
                category,
                reason,
                files,
            });
        }
    };
    for g in &idx.groups {
        if !g.kind.ends_with("缓存") {
            continue;
        }
        let mut buckets = HashMap::<Finding, Vec<usize>>::new();
        for &i in &g.files {
            if !std::mem::replace(&mut seen[i], true) {
                buckets
                    .entry(identify(idx, i, g.kind, homes, &mut blocks))
                    .or_default()
                    .push(i);
            }
        }
        add(g.dir, &g.owner, buckets);
    }
    // Site storage is often next to the cache and absent from cleanup groups.
    // Include it only in this report. Never add it to the cleanup inventory.
    for (id, d) in idx.dirs.iter().enumerate() {
        if d.boundary || d.range.is_empty() || !(under(&d.lower, &local) || under(&d.lower, &roam))
        {
            continue;
        }
        let store = private_store(&d.lower);
        let nested = re!(r"\\(?:cache|caches|cache_data|gpucache|code cache|缓存)(?:\\|$)")
            .is_match(&d.lower);
        let mut buckets = HashMap::<Finding, Vec<usize>>::new();
        for i in d.range.clone() {
            let f = &idx.files[i];
            if seen[i] || f.bytes == 0 {
                continue;
            }
            if let Some(reason) = store.or_else(|| private_file(&f.name)) {
                buckets.entry(reason).or_default().push(i);
            } else if nested || f.name.to_ascii_lowercase().ends_with(".cache") {
                buckets
                    .entry(identify(idx, i, "", homes, &mut blocks))
                    .or_default()
                    .push(i);
            }
        }
        if !buckets.is_empty() {
            let mut app = id;
            while app > 0 {
                let parent = idx.dirs[app].parent;
                let up = &idx.dirs[parent].lower;
                if up == &local || up == &roam || up.ends_with("\\user data") || parent == 0 {
                    if up.ends_with("\\user data") {
                        app = idx.dirs[parent].parent;
                    }
                    break;
                }
                app = parent;
            }
            add(id, label(idx.dirs[app].leaf()), buckets);
        }
    }
    apply_policy(idx, &rows);
    rows
}
