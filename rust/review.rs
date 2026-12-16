//! Separate the ability to request deletion from the recommendation policy.
use crate::{
    index::*,
    rules::{self, Group, MANUAL},
};
use std::collections::HashSet;
use winreg::{RegKey, enums::*};

fn version(text: &str) -> Option<[u32; 4]> {
    text.split('.')
        .map(|s| s.parse::<u32>().ok())
        .collect::<Option<Vec<_>>>()?
        .try_into()
        .ok()
}

// Do not infer the installed release from directory order. A newer folder
// can be staged while the registered release is still in use.
fn registered(product: &str, user: bool) -> Option<[u32; 4]> {
    let key = RegKey::predef(if user {
        HKEY_CURRENT_USER
    } else {
        HKEY_LOCAL_MACHINE
    })
    .open_subkey_with_flags(
        r"SOFTWARE\Microsoft\EdgeUpdate\Clients",
        KEY_READ | KEY_WOW64_32KEY,
    )
    .ok()?;
    let mut edge = None;
    let mut webview = None;
    for id in key.enum_keys().flatten() {
        let Ok(k) = key.open_subkey_with_flags(id, KEY_READ | KEY_WOW64_32KEY) else {
            continue;
        };
        let Ok(name) = k.get_value::<String, _>("name") else {
            continue;
        };
        let v = k
            .get_value::<String, _>("pv")
            .ok()
            .and_then(|v| version(&v));
        match name.as_str() {
            "Microsoft Edge" => edge = v,
            "Microsoft Edge WebView2 Runtime" => webview = v,
            _ => {}
        }
    }
    match product {
        "Edge" => edge,
        "Edge WebView2" => webview,
        "EdgeCore" => Some(edge?.min(webview?)),
        _ => None,
    }
}
pub fn obsolete(idx: &Index, root: usize) -> bool {
    let d = &idx.dirs[root];
    let local = env_path("LOCALAPPDATA");
    let Some(product) = rules::edge_root(&idx.dirs[d.parent].lower, &local) else {
        return false;
    };
    let Some(current) = registered(product, under(&d.lower, &local)) else {
        return false;
    };
    version(d.leaf()).is_some_and(|v| v < current)
}

fn add_group(
    idx: &mut Index,
    dir: usize,
    owner: &str,
    kind: &'static str,
    keywords: &str,
    files: Vec<usize>,
) {
    if files.is_empty() {
        return;
    }
    for &i in &files {
        idx.allowed[i] = MANUAL;
    }
    idx.groups.push(Group {
        dir,
        owner: owner.into(),
        kind,
        keywords: keywords.into(),
        files,
        temp: false,
        protected: false,
    });
}

fn reviewable(kind: &str) -> bool {
    matches!(
        kind,
        "应用缓存"
            | "诊断日志"
            | "日志待核对"
            | "临时文件"
            | "崩溃转储"
            | "构建缓存"
            | "并存旧版本"
            | "更新与安装"
            | "下载的安装包"
            | "未完成下载"
    )
}

pub fn prepare(idx: &mut Index) {
    let local = env_path("LOCALAPPDATA");
    let apps: HashSet<_> = idx
        .apps
        .iter()
        .filter(|a| !a.review && a.path.len() > 3)
        .map(|a| a.path.trim_end_matches('\\').to_lowercase())
        .collect();
    let mut installed = vec![false; idx.dirs.len()];
    let mut payload = vec![false; idx.dirs.len()];
    idx.app_core = vec![false; idx.files.len()];
    let windows = env_path("WINDIR");
    let mut metadata = Vec::new();
    for (id, d) in idx.dirs.iter().enumerate() {
        installed[id] = installed[d.parent]
            || apps.contains(&d.lower)
            || matches!(
                d.lower.as_str(),
                r"c:\program files" | r"c:\program files (x86)"
            );
        let leaf = d.leaf().to_ascii_lowercase();
        payload[id] = payload[d.parent]
            || matches!(
                leaf.as_str(),
                "cache"
                    | "caches"
                    | ".cache"
                    | "code cache"
                    | "gpucache"
                    | "logs"
                    | "temp"
                    | "tmp"
                    | "crashdumps"
            );
        if !d.system && installed[id] && !payload[id] {
            for i in d.range.clone() {
                idx.app_core[i] = true;
            }
        }
        let kind = match d.lower.as_str() {
            _ if !d.boundary
                && !windows.is_empty()
                && idx.dirs[d.parent].lower == windows
                && matches!(leaf.as_str(), "temp" | "systemtemp") =>
            {
                Some("系统临时文件")
            }
            r"c:\windows\softwaredistribution\download" => Some("更新下载包"),
            r"c:\programdata\package cache" => Some("安装包缓存"),
            _ => None,
        };
        if let Some(kind) = kind {
            metadata.push((id, kind));
        }
    }
    // A named record in a cleanup category can be reviewed, even if it
    // doesn't match a recommendation pattern. Claim each file once.
    let mut claimed = vec![false; idx.files.len()];
    for group in &mut idx.groups {
        let cleanup = reviewable(group.kind);
        group.files.retain(|&i| {
            if claimed[i] {
                return false;
            }
            if !cleanup && idx.allowed[i] == 0 {
                return true;
            }
            let f = &idx.files[i];
            if idx.dirs[f.dir].system && idx.allowed[i] == 0 {
                return true;
            }
            let runtime = crate::patterns::NO_FILE.is_match(&f.name);
            if idx.app_core[i] && runtime && group.kind != "下载的安装包" && !group.temp {
                idx.allowed[i] = 0;
                return true;
            }
            if idx.allowed[i] != 0 || cleanup {
                idx.app_core[i] = false;
                if idx.allowed[i] == 0 {
                    idx.allowed[i] = MANUAL;
                }
                claimed[i] = true;
            }
            true
        });
    }
    // Remove audit-only duplicates whose payload was attributed elsewhere.
    for group in &mut idx.groups {
        if group.protected && !reviewable(group.kind) {
            group.files.retain(|&i| !claimed[i]);
        }
    }
    let original = idx.groups.len();
    for (dir, kind) in metadata {
        let files = idx.descendants(dir);
        for &i in &files {
            idx.app_core[i] = false;
            idx.review_system.insert(i);
        }
        let (owner, keywords) = match kind {
            "安装包缓存" => ("安装包", "Setup 安装包旧安装包 Package Cache"),
            "更新下载包" => (
                "Windows",
                "Windows更新包 Windows Update SoftwareDistribution",
            ),
            _ if idx.dirs[dir].leaf().eq_ignore_ascii_case("SystemTemp") => {
                ("Windows", "系统临时文件 Windows SystemTemp")
            }
            _ => ("Windows", "系统临时文件 Windows Temp"),
        };
        add_group(idx, dir, owner, kind, keywords, files);
    }
    for (id, product, older) in rules::edge_versions(idx, &local) {
        if !older || !obsolete(idx, id) {
            continue;
        }
        let files = idx.descendants(id);
        for &i in &files {
            idx.old_edge.insert(i, id);
        }
        let kind = match product {
            "Edge" => "Edge 旧版",
            "Edge WebView2" => "WebView2 旧版",
            _ => "EdgeCore 旧版",
        };
        add_group(
            idx,
            id,
            "Microsoft Edge",
            kind,
            "Edge旧版 旧版本更新",
            files,
        );
    }
    for group in &mut idx.groups[..original] {
        group
            .files
            .retain(|i| !idx.old_edge.contains_key(i) && !idx.review_system.contains(i));
    }
    idx.groups.retain(|g| !g.files.is_empty());
    for i in 0..idx.allowed.len() {
        if idx.allowed[i] != 0 && idx.protected(i) {
            idx.allowed[i] = 0;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn system_temp_includes_children_but_not_lookalikes() {
        let windows = env_path("WINDIR");
        let mut idx = Index::default();
        for (parent, leaf) in [
            (0, r"C:\"),
            (0, &windows),
            (1, "SyStEmTeMp"),
            (2, "Cache"),
            (1, "SystemTempBackup"),
            (1, "System32"),
            (5, "SystemTemp"),
        ] {
            let id = idx.dirs.len();
            let path = if id < 2 {
                leaf.to_owned()
            } else {
                join(&idx.dirs[parent].path, leaf)
            };
            let mut d = Dir::new(path, parent, id != 0);
            if id > 0 {
                idx.dirs[parent].children.push(id);
            }
            d.range = id..id + 1;
            idx.dirs.push(d);
            idx.files.push(File {
                name: "payload".into(),
                dir: id,
                bytes: 100,
                created: 1,
                modified: 1,
                flags: 0,
            });
        }
        idx.allowed = vec![0; idx.files.len()];
        idx.groups.push(Group {
            dir: 3,
            owner: "Cache".into(),
            kind: "应用缓存",
            keywords: String::new(),
            files: vec![3],
            temp: false,
            protected: true,
        });
        prepare(&mut idx);
        assert_eq!(idx.allowed, [0, 0, MANUAL, MANUAL, 0, 0, 0]);
        assert_eq!(idx.groups.len(), 1);
        let g = &idx.groups[0];
        assert_eq!(
            (g.dir, g.owner.as_str(), g.kind, g.temp),
            (2, "Windows", "系统临时文件", false)
        );
        assert_eq!(g.files.len(), 2);
        assert!(idx.protected(4) && idx.protected(6));
    }
    #[test]
    fn protected_and_manual_paths_are_disjoint() {
        let mut idx = Index::default();
        for (dir, system) in [
            (r"C:\", false),
            (r"C:\Windows", true),
            (r"C:\Windows\Temp", true),
            (r"C:\ProgramData\Package Cache", false),
            (r"C:\Program Files", false),
        ] {
            let i = idx.dirs.len();
            let mut d = Dir::new(dir.into(), if i == 2 { 1 } else { 0 }, system);
            d.range = i..i + 1;
            idx.dirs.push(d);
            idx.files.push(File {
                name: ["bootmgr", "kernel.dll", "temp.bin", "old.msi", "client.exe"][i].into(),
                dir: i,
                bytes: 100,
                created: 1,
                modified: 1,
                flags: 0,
            });
        }
        idx.allowed = vec![0; 5];
        idx.groups.push(Group {
            dir: 3,
            owner: "cache".into(),
            kind: "应用缓存",
            keywords: String::new(),
            files: vec![3],
            temp: false,
            protected: false,
        });
        prepare(&mut idx);
        assert!(idx.protected(0) && idx.protected(1) && idx.protected(4));
        assert_eq!(idx.allowed, [0, 0, MANUAL, MANUAL, 0]);
        assert_eq!(
            idx.groups.iter().filter(|g| g.files.contains(&3)).count(),
            1
        );
        assert!(idx.groups.iter().any(|g| g.kind == "安装包缓存"));
    }
}
