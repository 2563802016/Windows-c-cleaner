use crate::index::{Index, env_path, join};
use std::{
    collections::{HashMap, HashSet},
    path::Path,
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
    pub icon: String,
}
pub fn read(idx: &Index) -> Vec<App> {
    let mut apps = Vec::new();
    let mut seen = HashSet::new();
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
                if !explicit {
                    let exe = if icon.is_empty() {
                        file("UninstallString")
                    } else {
                        icon.clone()
                    };
                    path = Path::new(&exe)
                        .parent()
                        .map(|p| p.display().to_string())
                        .unwrap_or_default();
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
                let bytes = dirs
                    .get(path.to_lowercase().as_str())
                    .copied()
                    .unwrap_or_else(|| {
                        k.get_value::<u32, _>("EstimatedSize").unwrap_or_default() as u64 * 1024
                    });
                let mut app = App {
                    review,
                    name,
                    path,
                    bytes,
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
            if !path.to_ascii_lowercase().starts_with("c:\\program files\\windowsapps\\"){continue}
            let name=k.get_value::<String,_>("DisplayName").ok().filter(|n|!n.starts_with('@')&&!n.starts_with("ms-resource:")&&!n.is_empty()).unwrap_or_else(||id.split('_').next().unwrap_or("").to_string());
            if !seen.insert((name.to_lowercase(),"store".into())){continue}
            let ready=store.contains(&id)&&!removal::protected(&name);
            let mut app=App{name,path,id,store_ready:ready,kind:"商店应用",..Default::default()};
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
    apps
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
