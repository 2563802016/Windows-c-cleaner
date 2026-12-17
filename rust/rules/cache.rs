//! Metadata-only inventory. A match never grants cleanup permission.
use super::*;

pub(crate) struct Match {
    pub dir: usize,
    pub owner: String,
    pub category: &'static str,
    pub reason: &'static str,
    pub files: Vec<usize>,
}

const REBUILD: &str = "通常可重建";
const PERSONAL: &str = "疑似个人信息";
const MIXED: &str = "可重建但可能含隐私";
const UNKNOWN: &str = "用途不明";
type Finding = (&'static str, &'static str);

fn private_store(path: &str) -> Option<&'static str> {
    if re!(r"\\(?:indexeddb|local storage|session storage|cachestorage|service worker\\cachestorage|storage\\default)(?:\\|$)").is_match(path) {
        Some("网站保存在电脑上的数据，删除后可能要重新登录，离线内容也可能丢失")
    } else if re!(r"\\(?:chats?|chat[ _-]?(?:logs?|history)|messages?|msg|attachments?|filestorage|file[ _-]?recv|聊天记录|附件)(?:\\|$)").is_match(path) {
        Some("聊天软件可能在这里保存消息和收发的文件，删除前请先备份")
    } else if re!(r"\\(?:sessions?|cookies|credentials|wallet|vault|accounts?)(?:\\|$)").is_match(path) {
        Some("这个文件夹可能保存了登录信息，删除后可能需要重新登录")
    } else {
        None
    }
}

fn private_file(name: &str) -> Option<&'static str> {
    if re!(r"^(?:cookies?|login data(?: for account)?|web data|logins\.json|key4\.db|(?:access[ _-]?|refresh[ _-]?)?tokens?|credentials?|accounts?|sessions?|sessionstore(?:\.jsonlz4)?)(?:[._-](?:db|json|dat|cache|sqlite|journal|wal|shm|bak|tmp))*$").is_match(name) {
        Some("从文件名看，可能保存了账号信息或你在网页上填写的内容")
    } else if re!(r"^(?:history|bookmarks|favicons|top sites|visited links|places\.sqlite|formhistory\.sqlite)(?:[._-](?:db|json|cache|journal|wal|shm|bak))*$").is_match(name) {
        Some("从文件名看，可能保存了浏览记录、收藏的网址或你在网页上填写的内容")
    } else {
        None
    }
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
    if let Some(reason) = private_store(path).or_else(|| private_file(name)) {
        return (PERSONAL, reason);
    }
    match kind {
        "缩略图缓存" => return (MIXED, "缩略图（文件夹里的小预览图）可能含私人照片。原图还在时，系统通常能重新生成"),
        "图标缓存" => return (REBUILD, "删除后，Windows 会重新生成文件和软件的图标"),
        "DirectX 缓存" => return (REBUILD, "DirectX 缓存（游戏等软件用来加快画面显示的文件）删后通常会重新生成，首次打开可能慢一些"),
        "安装包缓存" => return (UNKNOWN, "软件可能还需要这些安装文件，删除后可能无法修复或卸载软件"),
        _ => {}
    }
    if re!(r"\.(?:docx?|xlsx?|pptx?|pdf|jpe?g|png|heic|mov|mp4|amr|wav)(?:\.(?:cache|tmp))?$").is_match(name)
        || re!(r"\\(?:history|backups?|autosave|drafts?|saved games|savegames?|saves|存档|草稿)(?:\\|$)").is_match(path)
    {
        return (PERSONAL, "文档、照片、音视频或存档可能只有这一份，建议先备份");
    }
    if f.flags & 0x80001400 != 0 {
        return (UNKNOWN, "没有读到足够的文件信息，无法判断删除后有什么影响");
    }
    let relative = homes
        .into_iter()
        .filter(|home| !home.is_empty())
        .find_map(|home| {
            path.strip_prefix(home)?
                .strip_prefix('\\')
                .map(|p| (p, home == homes[0]))
        });
    if relative.is_some_and(|(p, local)| {
        (p.starts_with("pip\\")
            || p.starts_with("npm-cache\\")
            || p.starts_with("yarn\\")
            || p == r"code\cachedextensionvsixs")
            && app_cache_payload(p, local, name)
    }) {
        return (REBUILD, "软件之前下载的组件或插件。原下载地址仍可用时，通常能重新下载");
    }
    if relative.is_some()
        && re!(r"\\(?:dxcache|glcache|vkcache)$").is_match(path)
        && re!(r"^[a-f0-9]{8,64}\.(?:nvph|dxcache|glcache|bin|toc)$").is_match(name)
    {
        return (REBUILD, "显卡用来加快画面显示的文件。删除后通常会重新生成，游戏首次加载可能慢一些");
    }
    if relative.is_some()
        && re!(r"\\profiles\\[^\\]+\\cache2\\entries$").is_match(path)
        && re!(r"^[a-f0-9]{40}$").is_match(name)
    {
        return (MIXED, "浏览器可能保存了你看过的网页内容。再次打开网页时通常会重新下载");
    }
    let block = DATA_FILE.is_match(name)
        || name.eq_ignore_ascii_case("index")
        || (path.ends_with("\\index-dir") && name.eq_ignore_ascii_case("the-real-index"));
    let base = path.strip_suffix("\\index-dir").unwrap_or(path);
    if block && relative.is_some() {
        if re!(r"\\(?:gpu|shader|grshader|graphitedawn|dawn)cache$").is_match(base) {
            return (REBUILD, "GPU 缓存（显卡用来加快画面显示的文件）通常会在下次使用软件时重新生成");
        }
        if re!(r"\\code cache\\(?:js|wasm)$").is_match(base) {
            return (MIXED, "网页脚本（让网页功能运行的代码）可能透露你访问过哪些网站，再次打开时通常会重新生成缓存");
        }
        if base.ends_with(r"\cache\cache_data")
            || (base.ends_with("\\cache")
                && *blocks.entry(f.dir).or_insert_with(|| chromium(idx, f.dir)))
        {
            return (MIXED, "网页图片和文字可能含私人内容，再次打开网页时通常会重新下载");
        }
    }
    (UNKNOWN, "文件名或文件夹看起来像缓存，但无法确定删了能否再生成，建议保留")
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
                buckets.entry((PERSONAL, reason)).or_default().push(i);
            } else if nested || f.name.to_ascii_lowercase().ends_with(".cache") {
                buckets
                    .entry(identify(idx, i, CACHE, homes, &mut blocks))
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
    for row in &rows {
        if row.category == PERSONAL {
            for &i in &row.files {
                if idx.allowed[i] > MANUAL {
                    idx.allowed[i] = MANUAL;
                }
            }
        }
    }
    rows
}
