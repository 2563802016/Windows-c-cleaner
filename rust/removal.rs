//! Only an application ID from the original scan can request an uninstall.
//! Validate the registration and target again after the confirmation dialog.
use crate::inventory::App;
use regex::Regex;
use std::{
    collections::HashSet, fs, os::windows::fs::MetadataExt, path::Path, sync::LazyLock, thread,
    time::Duration,
};
use windows::{
    ApplicationModel::{Package, PackageSignatureKind},
    Management::Deployment::PackageManager,
    Win32::{
        Foundation::{CloseHandle, WAIT_OBJECT_0},
        Storage::FileSystem::GetDriveTypeW,
        System::{Threading::*, WinRT::*},
        UI::{Shell::*, WindowsAndMessaging::SW_SHOWNORMAL},
    },
    core::HSTRING,
};
use winreg::{RegKey, enums::*};

const BASE: &str = r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\";
#[derive(Default, PartialEq, Eq)]
pub struct Details {
    pub description: String,
    pub key: String,
    pub keep: bool,
    pub file: String,
    pub args: String,
    target: String,
    location: String,
    icon: String,
}
struct Apartment;
impl Apartment {
    fn enter() -> windows::core::Result<Self> {
        // WPF can request a registration check from its STA after a rescan.
        unsafe {
            if let Err(e) = RoInitialize(RO_INIT_MULTITHREADED) {
                if e.code() != windows::Win32::Foundation::RPC_E_CHANGED_MODE {
                    return Err(e);
                }
                RoInitialize(RO_INIT_SINGLETHREADED)?;
            }
        }
        Ok(Self)
    }
}
impl Drop for Apartment {
    fn drop(&mut self) {
        unsafe { RoUninitialize() }
    }
}

fn removable(p: &Package) -> windows::core::Result<bool> {
    let name = p.Id()?.Name()?.to_string().to_ascii_lowercase();
    Ok(!p.IsFramework()?
        && !p.IsResourcePackage()?
        && !p.IsBundle()?
        && !p.IsDevelopmentMode()?
        && p.SignatureKind()? == PackageSignatureKind::Store
        && !name.starts_with("microsoft.")
        && !name.starts_with("microsoftwindows"))
}
fn packages() -> windows::core::Result<Vec<Package>> {
    let it = PackageManager::new()?
        .FindPackagesByUserSecurityId(&HSTRING::new())?
        .First()?;
    let mut list = Vec::new();
    while it.HasCurrent()? {
        list.push(it.Current()?);
        it.MoveNext()?;
    }
    Ok(list)
}
pub fn store_ready() -> HashSet<String> {
    let Ok(_apt) = Apartment::enter() else {
        return HashSet::new();
    };
    packages()
        .unwrap_or_default()
        .into_iter()
        .filter(|p| removable(p).unwrap_or(false))
        .filter_map(|p| Some(p.Id().ok()?.FullName().ok()?.to_string()))
        .collect()
}
fn store(id: &str, execute: bool) -> windows::core::Result<bool> {
    let _apt = Apartment::enter()?;
    for p in packages()? {
        let full = p.Id()?.FullName()?;
        if full.to_string() != id {
            continue;
        }
        if execute {
            if !removable(&p)? {
                return Ok(false);
            }
            let result = PackageManager::new()?.RemovePackageAsync(&full)?.get()?;
            result.ExtendedErrorCode()?.ok()?;
        }
        return Ok(true);
    }
    Ok(false)
}
pub fn fixed(path: &str) -> bool {
    path.as_bytes().first().is_some_and(u8::is_ascii_alphabetic)
        && path[1..].starts_with(":\\")
        && unsafe { GetDriveTypeW(&HSTRING::from(&path[..3])) == 3 }
}
pub fn protected(name: &str) -> bool {
    static R: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new("(?i)驱动|Driver|Runtime|Redistributable|Framework|SDK|Service|AntiCheat|运行库|运行时|系统组件|安全组件").unwrap()
    });
    R.is_match(name)
}
fn parse(target: &str, dir: &str) -> Option<(String, String)> {
    static TARGET: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(
            r#"(?i)^(?:"([a-z]:\\[^"\r\n]+?\.exe)"|([a-z]:\\[^"\r\n]+?\.exe))(?:\s+([^\r\n]*))?$"#,
        )
        .unwrap()
    });
    static UNINSTALL: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(
            r"(?i)^(?:unins\d*|uninst.*|.+uninst|.*uninstall(?:er)?(?:[ ._-].*)?|卸载.*|.+卸载(?:程序)?|.+_software_manager)$",
        )
        .unwrap()
    });
    static SETUP: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"(?i)(?:setup|installer|update)$").unwrap());
    static REMOVE: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"(?i)(?:^|\s)(?:--?|/)(?:uninstall|remove)(?:$|\s|=)").unwrap()
    });
    static DENY: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"(?i)[&|<>]|(?:^|\s)(?:--?|/)(?:s|silent|verysilent|quiet|force|purge|delete-profile|delete-data)(?:$|\s|=)").unwrap()
    });
    let m = TARGET.captures(target)?;
    let file = m.get(1).or_else(|| m.get(2))?.as_str();
    let args = m.get(3).map_or("", |x| x.as_str());
    let exe = Path::new(file).file_stem()?.to_str()?;
    if dir.len() <= 3
        || !file
            .to_lowercase()
            .starts_with(&(dir.to_lowercase() + "\\"))
        || file[3..]
            .split('\\')
            .any(|p| p.is_empty() || p.ends_with(['.', ' ']) || p.contains(['/', ':', '\0']))
        || file.to_ascii_lowercase().starts_with("c:\\windows\\")
        || DENY.is_match(args)
        || args.contains('\0')
        || !(UNINSTALL.is_match(exe) || SETUP.is_match(exe) && REMOVE.is_match(args))
    {
        return None;
    }
    Some((file.into(), args.into()))
}
pub fn unlinked(path: &Path) -> bool {
    path.ancestors()
        .all(|q| fs::symlink_metadata(q).is_ok_and(|m| m.file_attributes() & 0x400 == 0))
}
fn launchable(file: &str) -> bool {
    let p = Path::new(file);
    fixed(file) && p.is_file() && unlinked(p)
}

// Only infer a wider root when a registered, interactive uninstaller owns
// the launcher's subtree. Never widen to a drive or shared parent.
pub fn inferred_root<'a>(icon_dir: &'a str, target: &str) -> Option<&'a str> {
    let parent = Path::new(icon_dir).ancestors().skip(1).take(3).find(|p| {
        let Some(dir) = p.to_str() else { return false };
        parse(target, dir).is_some_and(|(file, _)| {
            Path::new(&file)
                .parent()
                .is_some_and(|d| d.as_os_str().eq_ignore_ascii_case(p.as_os_str()))
                && launchable(&file)
        })
    })?;
    let dir = parent.to_str()?;
    if matches!(
        parent.file_name()?.to_str()?.to_ascii_lowercase().as_str(),
        "program files"
            | "program files (x86)"
            | "common files"
            | "windows"
            | "programdata"
            | "users"
            | "games"
            | "programs"
            | "apps"
            | "software"
    ) {
        return None;
    }
    let child = icon_dir[dir.len()..]
        .trim_start_matches('\\')
        .to_ascii_lowercase();
    matches!(
        child.as_str(),
        r"win32\deploy"
            | r"win64\deploy"
            | "bin"
            | r"bin\64bit"
            | r"bin\32bit"
            | "launcher"
            | "client"
    )
    .then_some(dir)
}

pub fn steam_root() -> Option<String> {
    RegKey::predef(HKEY_LOCAL_MACHINE)
        .open_subkey_with_flags(r"SOFTWARE\Valve\Steam", KEY_READ | KEY_WOW64_32KEY)
        .and_then(|k| k.get_value::<String, _>("InstallPath"))
        .ok()
        .filter(|root| fixed(root) && root.len() > 3)
}

fn steam_command(id: &str, target: &str, root: &str) -> Option<(String, String)> {
    let number = id.strip_prefix("Steam App ")?.parse::<u32>().ok()?;
    let args = format!("steam://uninstall/{number}");
    let file = format!(r"{}\steam.exe", root.trim_end_matches('\\'));
    (number > 0
        && (target.eq_ignore_ascii_case(&format!("\"{file}\" {args}"))
            || target.eq_ignore_ascii_case(&format!("{file} {args}"))))
    .then_some((file, args))
}
pub fn details(a: &App, k: &RegKey) -> Details {
    let text = |key: &str| k.get_value::<String, _>(key).unwrap_or_default();
    let flag = |key: &str| k.get_value::<u32, _>(key).ok() == Some(1) || text(key) == "1";
    let key = format!(
        "{} ({})\\{}{}",
        if a.registry & 1 != 0 {
            "CurrentUser"
        } else {
            "LocalMachine"
        },
        if a.registry & 4 != 0 {
            "Registry32"
        } else {
            "Registry64"
        },
        BASE,
        a.id
    );
    let mut d = Details {
        key,
        description: ["Publisher", "DisplayVersion", "InstallDate"]
            .map(text)
            .into_iter()
            .filter(|v| !v.is_empty())
            .collect::<Vec<_>>()
            .join("  ·  "),
        target: text("UninstallString").trim().into(),
        location: text("InstallLocation"),
        icon: text("DisplayIcon"),
        keep: flag("NoRemove")
            || protected(&a.name)
            || flag("SystemComponent")
            || k.get_raw_value("ParentKeyName").is_ok(),
        ..Default::default()
    };
    if d.keep || d.target.is_empty() || a.review {
        return d;
    }
    static GUID: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"(?i)^\{[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}\}$").unwrap()
    });
    if flag("WindowsInstaller") && GUID.is_match(&a.id) {
        let mut path = [0u16; 260];
        let n = unsafe {
            windows::Win32::System::SystemInformation::GetSystemDirectoryW(Some(&mut path))
        } as usize;
        if n > 0 && n < path.len() {
            d.file = format!(r"{}\msiexec.exe", String::from_utf16_lossy(&path[..n]));
            d.args = format!("/x {}", a.id);
        }
    } else if a.registry & 1 == 0 && a.id.starts_with("Steam App ") {
        if let Some((file, args)) = steam_root()
            .and_then(|root| steam_command(&a.id, &d.target, &root))
            .filter(|(file, _)| launchable(file))
        {
            d.file = file;
            d.args = args;
        }
    } else if let Some((file, args)) =
        parse(&d.target, &a.path).filter(|(file, _)| launchable(file))
    {
        d.file = file;
        d.args = args;
    }
    d
}
fn reopen(id: &str, registry: u32) -> std::io::Result<RegKey> {
    let h = if registry & 1 != 0 {
        HKEY_CURRENT_USER
    } else {
        HKEY_LOCAL_MACHINE
    };
    let view = if registry & 4 != 0 {
        KEY_WOW64_32KEY
    } else {
        KEY_WOW64_64KEY
    };
    RegKey::predef(h).open_subkey_with_flags(format!("{BASE}{id}"), KEY_READ | view)
}
pub fn present(registry: u32, id: &str, name: &str) -> Option<bool> {
    if id.is_empty() {
        return None;
    }
    if registry == 0 {
        return store(id, false).ok();
    }
    match reopen(id, registry) {
        Ok(k)
            if k.get_value::<String, _>("DisplayName")
                .is_ok_and(|n| n == name) =>
        {
            Some(true)
        }
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Some(false),
        _ => None,
    }
}
fn launch(d: &Details) -> windows::core::Result<i32> {
    let file = HSTRING::from(&d.file);
    let args = HSTRING::from(&d.args);
    let dir = HSTRING::from(Path::new(&d.file).parent().unwrap());
    let mut info = SHELLEXECUTEINFOW {
        cbSize: std::mem::size_of::<SHELLEXECUTEINFOW>() as u32,
        fMask: SEE_MASK_NOCLOSEPROCESS | SEE_MASK_NOASYNC,
        lpFile: windows::core::PCWSTR(file.as_ptr()),
        lpParameters: windows::core::PCWSTR(args.as_ptr()),
        lpDirectory: windows::core::PCWSTR(dir.as_ptr()),
        nShow: SW_SHOWNORMAL.0,
        ..Default::default()
    };
    unsafe {
        ShellExecuteExW(&mut info)?;
        if info.hProcess.is_invalid() {
            return Ok(-1);
        }
        // Steam can stay open after removal. The UI monitors the game's registration.
        if d.file.to_ascii_lowercase().ends_with(r"\steam.exe")
            && d.args.starts_with("steam://uninstall/")
        {
            let _ = CloseHandle(info.hProcess);
            return Ok(-1);
        }
        let mut code = 0;
        let ok = WaitForSingleObject(info.hProcess, INFINITE) == WAIT_OBJECT_0
            && GetExitCodeProcess(info.hProcess, &mut code).is_ok();
        let _ = CloseHandle(info.hProcess);
        Ok(if ok { code as i32 } else { -1 })
    }
}
pub fn uninstall(a: &App) -> Result<i32, String> {
    let changed = "应用登记或卸载程序已变化，请重新扫描。";
    if a.review || a.details.keep || a.id.is_empty() {
        return Err(changed.into());
    }
    if a.registry == 0 {
        return match a.store_ready && store(&a.id, true).map_err(|e| e.to_string())? {
            true => Ok(0),
            false => Err(changed.into()),
        };
    }
    let k = reopen(&a.id, a.registry).map_err(|_| changed)?;
    if a.details.file.is_empty()
        || k.get_value::<String, _>("DisplayName").ok().as_ref() != Some(&a.name)
        || details(a, &k) != a.details
        || !launchable(&a.details.file)
    {
        return Err(changed.into());
    }
    let code = launch(&a.details).map_err(|e| e.to_string())?;
    if code == 0 {
        for _ in 0..12 {
            if present(a.registry, &a.id, &a.name) != Some(true) {
                break;
            }
            thread::sleep(Duration::from_millis(500));
        }
    }
    Ok(code)
}
#[cfg(test)]
mod tests {
    #[test]
    fn only_interactive_uninstallers_under_app_root() {
        let dir = r"C:\Example";
        assert!(super::parse(r#""C:\Example\Uninstall.exe" /show"#, dir).is_some());
        assert!(super::parse(r"C:\Example\setup.exe --uninstall", dir).is_some());
        assert!(super::parse(r"C:\Example\卸载哔哩哔哩.exe", dir).is_some());
        assert!(super::parse(r"C:\Example\英雄联盟卸载.exe", dir).is_some());
        assert!(super::parse(r"C:\Example\TIMUninst.exe", dir).is_some());
        for cmd in [
            r"C:\Example\卸载工具.exe /silent",
            r"C:\Example\卸载.exe --force",
            r"C:\Example\setup.exe",
            r"C:\Example\unins000.exe /S",
            r"C:\Example\uninstall.exe --purge",
            r"C:\Example\..\uninstall.exe",
            r"C:\Example2\uninstall.exe",
            r"C:\Example\uninstall.exe & run",
            r"C:\Example\cmd.exe",
        ] {
            assert!(super::parse(cmd, dir).is_none(), "{cmd}");
        }
    }
    #[test]
    fn steam_requires_the_registered_client_and_exact_game_id() {
        let target = r#""E:\Steam\steam.exe" steam://uninstall/255710"#;
        let check = |id: &str, cmd: &str| super::steam_command(id, cmd, r"E:\Steam");
        assert!(check("Steam App 255710", target).is_some());
        assert!(check("Steam App 42", target).is_none());
        assert!(check("Steam App 255710", &format!("{target} -silent")).is_none());
        assert!(check("Steam App 255710", &target.replace("E:", "F:")).is_none());
    }
}
