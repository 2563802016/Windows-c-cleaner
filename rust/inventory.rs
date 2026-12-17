use crate::index::{Index, env_path, join};
use std::{
    collections::{HashMap, HashSet},
    fs,
    os::windows::fs::MetadataExt,
    path::{Path, PathBuf},
};
use winreg::{RegKey, enums::*};

use crate::removal;
#[derive(Default)]
pub struct App {
    pub details: removal::Details,
    pub review: bool,
    pub store_ready: bool,
    pub name: String,
    pub id: String,
    pub registry: u32,
    pub path: String,
    pub kind: &'static str,
    pub bytes: u64,
    pub estimated: bool,
    pub icon: String,
}

// Other volumes have no C: index. Only read directory entries, never follow
// junctions or add these files to the cleanup index.
fn directory_size(path: &Path, steam_client: bool, running: &impl Fn() -> bool) -> Option<u64> {
    if path.parent().is_none() || !removal::unlinked(path) {
        return None;
    }
    let mut pending = vec![path.to_owned()];
    let mut bytes = 0u64;
    let mut count = 0usize;
    while let Some(dir) = pending.pop() {
        if count % 128 == 0 && !running() {
            return None;
        }
        count += 1;
        for item in fs::read_dir(&dir).ok()? {
            let item = item.ok()?;
            let meta = item.metadata().ok()?;
            if meta.file_attributes() & 0x400 != 0 {
                continue;
            }
            if meta.is_dir() {
                if steam_client && dir == path && item.file_name().eq_ignore_ascii_case("steamapps")
                {
                    continue;
                }
                pending.push(item.path());
            } else {
                bytes = bytes.checked_add(meta.len())?;
            }
        }
    }
    Some(bytes)
}

// A moved Store package can have a junction on C:. Accept only the same
// package ID directly under WindowsApps on a fixed disk for measurement.
fn package_size(path: &str, id: &str, running: &impl Fn() -> bool) -> Option<u64> {
    let resolved = fs::canonicalize(path).ok()?;
    let value = resolved.to_str()?.trim_start_matches(r"\\?\");
    if !removal::fixed(value) || !value[2..].eq_ignore_ascii_case(&format!(r"\WindowsApps\{id}")) {
        return directory_size(Path::new(path), false, running);
    }
    directory_size(Path::new(value), false, running)
}

fn vdf_values<'a>(data: &'a str, key: &'a str) -> impl Iterator<Item = &'a str> {
    data.lines().filter_map(move |line| {
        let mut fields = line.trim().split('"');
        (fields.next()? == "" && fields.next()? == key && fields.next()?.trim().is_empty())
            .then(|| fields.next())
            .flatten()
    })
}

fn steam_libraries() -> Vec<PathBuf> {
    let Some(root) = removal::steam_root() else {
        return vec![];
    };
    let base = Path::new(&root).join("steamapps");
    let data = fs::read_to_string(base.join("libraryfolders.vdf")).unwrap_or_default();
    let mut libraries = vec![base];
    for path in vdf_values(&data, "path") {
        let path = path.replace(r"\\", r"\");
        if removal::fixed(&path) {
            let library = Path::new(&path).join("steamapps");
            if !libraries.contains(&library) {
                libraries.push(library);
            }
        }
    }
    libraries
}

// A Steam game's icon is in a shared folder and cannot identify the game.
fn steam_game(libraries: &[PathBuf], id: &str) -> Option<String> {
    let number = id
        .strip_prefix("Steam App ")?
        .parse::<u32>()
        .ok()?
        .to_string();
    libraries.iter().find_map(|library| {
        let manifest = library.join(format!("appmanifest_{number}.acf"));
        let data = fs::read_to_string(manifest).ok()?;
        if vdf_values(&data, "appid").next()? != number {
            return None;
        }
        let name = vdf_values(&data, "installdir").next()?;
        if name.is_empty() || name.contains(['\\', '/', ':']) || name.ends_with(['.', ' ']) {
            return None;
        }
        let path = library.join("common").join(name);
        path.is_dir().then(|| path.display().to_string())
    })
}

pub fn read(idx: &Index, running: impl Fn() -> bool) -> Option<Vec<App>> {
    let mut apps = Vec::new();
    let mut seen = HashSet::new();
    let mut sizes = HashMap::new();
    let libraries = std::cell::LazyCell::new(steam_libraries);
    let target =
        regex::Regex::new(r#"(?i)^"?([a-z]:\\[^"\r\n]*?\.(?:exe|ico|dll))(?:[", ]|$)"#).unwrap();
    let update=regex::Regex::new(r"(?i)^(?:Security Update for |Update for |Windows (?:Update|Setup)|Microsoft Update Health Tools|KB\d+)").unwrap();
    let dirs: HashMap<_, _> = idx
        .dirs
        .iter()
        .map(|d| (d.lower.as_str(), d.bytes))
        .collect();
    let local = env_path("LOCALAPPDATA");
    let reserved = [
        local.clone(),
        env_path("APPDATA"),
        env_path("ProgramData"),
        join(&local, "programs"),
        join(&local, "packages"),
        env_path("ProgramFiles"),
        env_path("ProgramFiles(x86)"),
        join(&local, "microsoft"),
        join(&env_path("APPDATA"), "microsoft"),
        join(&env_path("USERPROFILE"), r"appdata\locallow"),
    ];
    for hive in [HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE] {
        for view in [KEY_WOW64_32KEY, KEY_WOW64_64KEY] {
            let Ok(key) = RegKey::predef(hive).open_subkey_with_flags(
                r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                KEY_READ | view,
            ) else {
                continue;
            };
            for id in key.enum_keys().flatten() {
                let Ok(k) = key.open_subkey_with_flags(&id, KEY_READ | view) else {
                    continue;
                };
                let Ok(name) = k.get_value::<String, _>("DisplayName") else {
                    continue;
                };
                if name.trim().is_empty()
                    || update.is_match(&name)
                    || k.get_value::<u32, _>("SystemComponent").ok() == Some(1)
                    || k.get_raw_value("ParentKeyName").is_ok()
                    || k.get_value::<String, _>("SystemComponent")
                        .is_ok_and(|s| s == "1")
                {
                    continue;
                }
                let value = |key: &str| {
                    k.get_value::<String, _>(key)
                        .unwrap_or_default()
                        .trim()
                        .replace('/', "\\")
                };
                let file = |key: &str| {
                    target
                        .captures(&value(key))
                        .map(|m| m[1].to_owned())
                        .unwrap_or_default()
                };
                let icon = file("DisplayIcon");
                let mut path = value("InstallLocation")
                    .trim_matches(['"', ' ', '\\'])
                    .to_string();
                let explicit = path.len() > 2;
                if !explicit && id.starts_with("Steam App ") {
                    path = steam_game(&libraries, &id).unwrap_or_default();
                } else if !explicit {
                    let exe = if icon.is_empty() {
                        file("UninstallString")
                    } else {
                        icon.clone()
                    };
                    path = Path::new(&exe)
                        .parent()
                        .map(|p| p.display().to_string())
                        .unwrap_or_default();
                    if let Some(root) = removal::inferred_root(
                        &path,
                        &k.get_value::<String, _>("UninstallString")
                            .unwrap_or_default(),
                    ) {
                        path = root.to_owned();
                    }
                }
                if path.len() < 4
                    || !path.as_bytes()[0].is_ascii_alphabetic()
                    || !path[1..].starts_with(":\\")
                    || path[3..]
                        .split('\\')
                        .any(|p| p == ".." || p == "." || p.contains(':'))
                    || !seen.insert((name.to_lowercase(), path.to_lowercase()))
                {
                    continue;
                }
                let lower = path.to_lowercase();
                if reserved.contains(&lower) || lower.contains("\\package cache\\") {
                    continue;
                }
                let external = !lower.starts_with("c:\\");
                let review = !external && !dirs.contains_key(lower.as_str());
                if (external && (!removal::fixed(&path) || !Path::new(&path).is_dir()))
                    || (review
                        && (!explicit
                            || lower.starts_with("c:\\windows\\")
                            || Path::new(&path).exists()
                            || !lower
                                .rsplit_once('\\')
                                .is_some_and(|(p, _)| dirs.contains_key(p))))
                {
                    continue;
                }
                let estimate =
                    k.get_value::<u32, _>("EstimatedSize").unwrap_or_default() as u64 * 1024;
                let measured = dirs.get(lower.as_str()).copied().filter(|n| *n > 0);
                let estimated = measured.is_none() && estimate > 0;
                let mut bytes = measured.unwrap_or(estimate);
                if external && bytes == 0 {
                    if !running() {
                        return None;
                    }
                    bytes = *sizes.entry(lower).or_insert_with(|| {
                        directory_size(Path::new(&path), id.eq_ignore_ascii_case("Steam"), &running)
                            .unwrap_or_default()
                    });
                }
                let mut app = App {
                    review,
                    name,
                    path,
                    bytes,
                    estimated,
                    icon,
                    id,
                    registry: (if hive == HKEY_CURRENT_USER { 1 } else { 2 })
                        + if view == KEY_WOW64_32KEY { 4 } else { 0 },
                    kind: if explicit {
                        "安装目录"
                    } else {
                        "推测位置"
                    },
                    ..Default::default()
                };
                app.details = removal::details(&app, &k);
                apps.push(app);
            }
        }
    }
    let store = removal::store_ready();
    let skip=regex::Regex::new(r"(?i)_cw5n1h2txyewy$|^(?:MicrosoftWindows\.|MicrosoftCorporationII\.WinAppRuntime|Microsoft\.(?:AccountsControl|ApplicationCompatibility|AsyncText|BioEnrollment|CredDialog|ECApp|Ink\.|LanguageExperience|LockApp|MPEG2Video|AVCEncoder|StartExperiences|WidgetsPlatform|WinAppRuntime|Winget\.Source|Windows|UI\.|NET\.|VCLibs|Services\.Store|StorePurchase|SecHealth|DesktopAppInstaller|Win32|AAD|HEIF|HEVC|WebMedia|VP9|AV1|Webp|RawImage|DirectX)|Windows\.|cr\.sb\.)").unwrap();
    if let Ok(packs)=RegKey::predef(HKEY_CURRENT_USER).open_subkey(r"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"){
        for id in packs.enum_keys().flatten(){
            if skip.is_match(&id){continue}
            let Ok(k)=packs.open_subkey(&id)else{continue};
            let Ok(path)=k.get_value::<String,_>("PackageRootFolder")else{continue};
            if !path.eq_ignore_ascii_case(&format!(r"C:\Program Files\WindowsApps\{id}")){continue}
            if !running() {return None}
            if !store.contains(&id) && fs::metadata(&path).is_err_and(|e|e.kind()==std::io::ErrorKind::NotFound){continue}
            let name=k.get_value::<String,_>("DisplayName").ok().filter(|n|!n.starts_with('@')&&!n.starts_with("ms-resource:")&&!n.is_empty()).unwrap_or_else(||id.split('_').next().unwrap_or("").to_string());
            if !seen.insert((name.to_lowercase(),"store".into())){continue}
            let ready=store.contains(&id)&&!removal::protected(&name);
            let bytes=dirs.get(path.to_lowercase().as_str()).copied().filter(|n| *n>0)
                .or_else(|| package_size(&path,&id,&running)).unwrap_or_default();
            let mut app=App{name,path,id,bytes,store_ready:ready,kind:"商店应用",..Default::default()};
            app.details.keep=removal::protected(&app.name);
            apps.push(app);
        }
    }
    let roots = [
        env_path("ProgramFiles"),
        env_path("ProgramFiles(x86)"),
        join(&env_path("LOCALAPPDATA"), "programs"),
    ];
    for d in &idx.dirs {
        if !d.system
            && d.bytes > 0
            && roots.contains(&idx.dirs[d.parent].lower)
            && !apps.iter().any(|a| a.path.eq_ignore_ascii_case(&d.path))
        {
            apps.push(App {
                name: d.leaf().into(),
                path: d.path.clone(),
                bytes: d.bytes,
                id: String::new(),
                registry: 0,
                kind: "程序目录",
                ..Default::default()
            });
        }
    }
    apps.sort_by_key(|a| std::cmp::Reverse(a.bytes));
    Some(apps)
}
pub fn aliases(apps: &[App]) -> HashMap<String, String> {
    let mut out = HashMap::<String, String>::new();
    for a in apps.iter().filter(|a| !a.review) {
        for key in [
            Path::new(&a.path).file_name(),
            Path::new(&a.icon).file_stem(),
        ]
        .into_iter()
        .flatten()
        {
            let k = key.to_string_lossy().to_lowercase();
            if k.len() < 3
                || matches!(
                    k.as_str(),
                    "application"
                        | "bin"
                        | "data"
                        | "common"
                        | "client"
                        | "app"
                        | "setup"
                        | "uninstall"
                        | "update"
                        | "programs"
                        | "launcher"
                )
            {
                continue;
            }
            out.entry(k)
                .and_modify(|v| {
                    if *v != a.name {
                        v.clear()
                    }
                })
                .or_insert_with(|| a.name.clone());
        }
    }
    out.retain(|_, v| !v.is_empty());
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn missing_estimates_use_the_app_tree_and_not_the_shared_library() {
        let root = std::env::temp_dir().join(format!("cleanc-apps-{}", std::process::id()));
        fs::create_dir(&root).unwrap();
        let library = root.join("steamapps");
        let game = library.join(r"common\Test Game");
        let launcher = game.join(r"Win32\deploy");
        fs::create_dir_all(&launcher).unwrap();
        let exe = game.join("uninstaller.exe");
        fs::write(&exe, b"test").unwrap();
        fs::write(launcher.join("game.bin"), [0; 123]).unwrap();
        fs::write(
            library.join("appmanifest_42.acf"),
            "\"appid\" \"42\"\n\"installdir\" \"Test Game\"",
        )
        .unwrap();
        assert_eq!(
            steam_game(&[library], "Steam App 42").as_deref(),
            game.to_str()
        );
        assert_eq!(
            removal::inferred_root(launcher.to_str().unwrap(), exe.to_str().unwrap()),
            game.to_str()
        );
        assert_eq!(directory_size(&game, false, &|| true), Some(127));
        assert_eq!(directory_size(&root, true, &|| true), Some(0));
        assert_eq!(directory_size(&game, false, &|| false), None);
        fs::remove_dir_all(&root).unwrap();
    }
}
