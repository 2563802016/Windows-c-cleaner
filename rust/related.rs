use crate::{Batch, index::*, inventory::App};
use regex::Regex;
use std::collections::{HashMap, HashSet};
use std::path::Path;
use std::sync::LazyLock;
use winreg::{RegKey, enums::*};

fn key(s: &str) -> String {
    static VERSION: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"\s+(?:版本\s*)?\d+\..*$").unwrap());
    VERSION
        .replace(s, "")
        .chars()
        .filter(|c| c.is_alphanumeric())
        .flat_map(char::to_lowercase)
        .collect()
}
fn leaf(s: &str) -> &str {
    s.rsplit('\\').next().unwrap_or("")
}
fn specific(name: &str) -> bool {
    static COMMON: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"^(?:app|apps|application|bin|client|common|data|default|desktop|download|downloads|game|games|icons?|launcher|local|logs|main|programs|runtime|setup|shared|temp|tools|unins\d*|uninstall.*|update|updater|user|userdata|windows|cache|packages|programfiles.*|system32)$").unwrap()
    });
    name.chars().count() >= 3 && !COMMON.is_match(name)
}
fn owners(apps: &[App]) -> HashMap<String, String> {
    let mut owners = HashMap::<String, String>::new();
    for a in apps.iter().filter(|a| !a.review) {
        let stem = Path::new(&a.icon)
            .file_stem()
            .and_then(|s| s.to_str())
            .unwrap_or_default();
        for alias in [&a.name[..], leaf(&a.path), stem] {
            let k = key(alias);
            if specific(&k) {
                owners
                    .entry(k)
                    .and_modify(|name| {
                        if *name != a.name {
                            name.clear()
                        }
                    })
                    .or_insert_with(|| a.name.clone());
            }
        }
    }
    owners.retain(|_, name| !name.is_empty());
    owners
}
pub fn review(s: &Index, b: &mut Batch) -> Option<()> {
    let names = owners(&s.apps);
    let registered: HashSet<_> = s.apps.iter().map(|a| key(&a.name)).collect();
    for &i in &s.data {
        let d = &s.dirs[i];
        if d.bytes == 0 {
            continue;
        }
        let n = d.leaf().to_lowercase();
        let k = key(n.strip_suffix("-updater").unwrap_or(&n));
        if let Some(owner) = names.get(&k) {
            b.number(8);
            b.text(d.leaf());
            b.text(owner);
            b.maybe()?;
            continue;
        }
        if registered.contains(&k)
            || matches!(
                s.dirs[d.parent].lower.rsplit('\\').next(),
                Some("microsoft" | "packages")
            )
            || matches!(
                n.as_str(),
                "windows"
                    | "temp"
                    | "packages"
                    | "common"
                    | "package cache"
                    | "programs"
                    | "locallow"
                    | "cache"
                    | "appdata"
                    | "virtualstore"
                    | "system"
            )
        {
            continue;
        }
        if n.ends_with("-updater")
            || d.children.iter().any(|&id| {
                matches!(
                    s.dirs[id].leaf().to_lowercase().as_str(),
                    "cache" | "gpucache" | "logs" | "code cache"
                )
            })
        {
            b.number(9);
            b.number(i);
            b.maybe()?;
        }
    }
    Some(())
}
pub fn related(s: &Index, fields: &str, b: &mut Batch) -> Option<()> {
    let mut f = fields.split('\0');
    let name = f.next()?;
    let path = f.next()?;
    let kind = f.next()?;
    let mut roots = vec![path.to_owned()];
    roots.extend(f.filter(|s| !s.is_empty()).map(str::to_owned));
    let local = env_path("LOCALAPPDATA");
    let roam = env_path("APPDATA");
    let user = env_path("USERPROFILE");
    let bases = [
        local.clone(),
        roam.clone(),
        join(&user, "appdata\\locallow"),
        env_path("ProgramData"),
        join(&local, "packages"),
        join(&local, "microsoft"),
        join(&roam, "microsoft"),
        join(&user, ".cache"),
    ];
    let programs = [
        env_path("ProgramFiles"),
        env_path("ProgramFiles(x86)"),
        join(&local, "programs"),
    ];
    if kind != "review" {
        let mut keys: HashSet<_> = owners(&s.apps)
            .into_iter()
            .filter(|(_, v)| v.eq_ignore_ascii_case(name))
            .map(|(k, _)| k)
            .collect();
        keys.extend(
            [key(name), key(leaf(path))]
                .into_iter()
                .filter(|k| specific(k)),
        );
        if kind == "商店应用" {
            let parts: Vec<_> = leaf(path).split('_').collect();
            if parts.len() >= 2 {
                roots.push(join(&bases[4], &format!("{}_{}", parts[0], parts.last()?)))
            }
        }
        for d in &s.dirs {
            let parent = &s.dirs[d.parent];
            if !(bases.contains(&parent.lower) || bases.contains(&s.dirs[parent.parent].lower)) {
                continue;
            }
            let n = d.leaf().to_lowercase();
            if keys.contains(&key(n.strip_suffix("-updater").unwrap_or(&n))) {
                roots.push(d.path.clone());
            }
        }
    }
    let mut unique = HashSet::new();
    roots.retain(|r| {
        let p = r.to_lowercase();
        p.starts_with("c:\\")
            && p.len() > 3
            && !bases.contains(&p)
            && !programs.contains(&p)
            && unique.insert(p)
    });
    for root in &roots {
        b.number(1);
        b.text(root);
    }
    for (i, g) in s.groups.iter().enumerate() {
        if !g.protected && unique.iter().any(|r| under(&s.dirs[g.dir].lower, r)) {
            b.number(2);
            b.number(i);
        }
    }
    let mut hints = HashSet::new();
    for candidate in [name, leaf(path)] {
        if candidate.chars().count() < 3
            || candidate.contains(['\\', '/'])
            || !hints.insert(candidate.to_lowercase())
        {
            continue;
        }
        for (h, label) in [
            (HKEY_CURRENT_USER, "HKEY_CURRENT_USER"),
            (HKEY_LOCAL_MACHINE, "HKEY_LOCAL_MACHINE"),
        ] {
            let k = format!(r"Software\{candidate}");
            if RegKey::predef(h)
                .open_subkey_with_flags(&k, KEY_READ)
                .is_ok()
            {
                b.number(3);
                b.text(&format!(r"{label}\{k}"))
            }
        }
    }
    b.send()
}

#[cfg(test)]
mod tests {
    #[test]
    fn ambiguous_owner_is_not_assigned() {
        let app = |name: &str| super::App {
            name: name.into(),
            path: r"C:\Apps\ClientData".into(),
            ..Default::default()
        };
        let one = app("One");
        assert_eq!(
            super::owners(std::slice::from_ref(&one))["clientdata"],
            "One"
        );
        assert!(!super::owners(&[one, app("Two")]).contains_key("clientdata"));
    }
}
