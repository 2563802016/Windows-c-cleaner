use crate::{index::Index, rules::BLOCK};
use std::{
    fs, io,
    os::windows::{
        fs::{MetadataExt, OpenOptionsExt},
        io::AsRawHandle,
    },
};
use windows_sys::Win32::Storage::FileSystem::*;

#[link(name = "sfc", kind = "raw-dylib")]
unsafe extern "system" {
    fn SfcIsFileProtected(unused: *mut std::ffi::c_void, path: *const u16) -> i32;
}
fn valid_path(path: &str) -> bool {
    if !path.starts_with("C:\\")
        || path.encode_utf16().count() > 255
        || path[3..].contains([':', '/', '\0'])
        || path[3..]
            .split('\\')
            .any(|s| s.is_empty() || s.ends_with(['.', ' ']))
    {
        return false;
    }
    true
}

// Check recommendation eligibility. Deletion repeats all
// identity checks under the same exclusive handle as the disposition call.
pub fn preflight(idx: &Index, i: usize) -> Result<(), &'static str> {
    let path = idx.full(i);
    let f = &idx.files[i];
    if idx.protected(i) || !valid_path(&path) {
        return Err("受保护属性");
    }
    let h = fs::OpenOptions::new()
        .access_mode(FILE_READ_ATTRIBUTES | DELETE)
        .share_mode(0)
        .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT)
        .open(path)
        .map_err(|e| {
            if e.kind() == io::ErrorKind::PermissionDenied {
                "权限不足"
            } else {
                "文件占用"
            }
        })?;
    let mut info: BY_HANDLE_FILE_INFORMATION = unsafe { std::mem::zeroed() };
    if unsafe { GetFileInformationByHandle(h.as_raw_handle(), &mut info) } == 0
        || info.nNumberOfLinks != 1
        || info.dwFileAttributes & (BLOCK | FILE_ATTRIBUTE_HIDDEN) != 0
    {
        return Err("链接或受保护属性");
    }
    let m = h.metadata().map_err(|_| "无法读取属性")?;
    if m.file_size() != f.bytes
        || m.last_write_time() != f.modified
        || m.creation_time() != f.created
    {
        return Err("文件已变化");
    }
    Ok(())
}
// A file ID has meaning only within its immutable snapshot. No caller-supplied path.
pub fn remove(idx: &Index, i: usize, level: u8) -> i32 {
    // Level 4 is an explicit single-file request from the disk view only.
    if !matches!(level, 1..=4)
        || idx.allowed.get(i) != Some(&(if level == 4 { 0 } else { level }))
        || idx.protected(i)
    {
        return 1;
    }
    let old_root = idx.old_edge.get(&i);
    if old_root.is_some_and(|&root| !crate::review::obsolete(idx, root)) {
        return 1;
    }
    let path = idx.full(i);
    let f = &idx.files[i];
    if !valid_path(&path) || f.flags & BLOCK != 0 {
        return 1;
    }
    let mut wide: Vec<_> = path.encode_utf16().chain([0]).collect();
    if unsafe { SfcIsFileProtected(std::ptr::null_mut(), wide.as_ptr()) } != 0 {
        return 2;
    }
    // Recheck every ancestor, including C:\, without opening a metadata
    // handle for each one. Never cache a previous file's directory checks.
    for end in 3..wide.len() - 1 {
        if end != 3 && wide[end] != b'\\' as u16 {
            continue;
        }
        let saved = wide[end];
        wide[end] = 0;
        let flags = unsafe { GetFileAttributesW(wide.as_ptr()) };
        wide[end] = saved;
        if flags == INVALID_FILE_ATTRIBUTES
            || flags & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)
                != FILE_ATTRIBUTE_DIRECTORY
        {
            return 3;
        }
    }
    let h = match fs::OpenOptions::new()
        .access_mode(DELETE | FILE_READ_ATTRIBUTES)
        .share_mode(0)
        .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT)
        .open(&path)
    {
        Ok(h) => h,
        Err(e) => {
            return match e.raw_os_error() {
                Some(32 | 33) => 4,
                Some(5) => 5,
                Some(2 | 3) => 6,
                _ => 7,
            };
        }
    };
    let raw = h.as_raw_handle();
    let mut info: BY_HANDLE_FILE_INFORMATION = unsafe { std::mem::zeroed() };
    if unsafe { GetFileInformationByHandle(raw, &mut info) } == 0 {
        return 7;
    }
    if info.nNumberOfLinks != 1 && old_root.is_none() {
        return 8;
    }
    let mut out = [0u16; 512];
    let len =
        unsafe { GetFinalPathNameByHandleW(raw, out.as_mut_ptr(), out.len() as u32, 0) } as usize;
    if len == 0
        || len >= out.len()
        || !out[..len]
            .iter()
            .copied()
            .eq(format!(r"\\?\{path}").encode_utf16())
    {
        return 9;
    }
    let pair = |hi: u32, lo: u32| ((hi as u64) << 32) | lo as u64;
    let c = info.ftCreationTime;
    let w = info.ftLastWriteTime;
    if info.dwFileAttributes & BLOCK != 0
        || info.dwFileAttributes & FILE_ATTRIBUTE_HIDDEN != f.flags & FILE_ATTRIBUTE_HIDDEN
        || f.created != pair(c.dwHighDateTime, c.dwLowDateTime)
        || f.modified != pair(w.dwHighDateTime, w.dwLowDateTime)
        || f.bytes != pair(info.nFileSizeHigh, info.nFileSizeLow)
    {
        return 6;
    }
    let disposition = FILE_DISPOSITION_INFO { DeleteFile: 1 };
    if unsafe {
        SetFileInformationByHandle(
            raw,
            FileDispositionInfo,
            (&disposition as *const FILE_DISPOSITION_INFO).cast(),
            std::mem::size_of_val(&disposition) as u32,
        )
    } == 0
    {
        return if io::Error::last_os_error().raw_os_error() == Some(5) {
            5
        } else {
            10
        };
    }
    drop(h);
    0
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{index::*, rules::OPTIONAL};

    #[test]
    fn reject_changed_ancestor() {
        let path = std::env::temp_dir().join(format!(
            "CleanC-ancestor-{}-{}",
            std::process::id(),
            crate::rules::now()
        ));
        fs::create_dir(&path).unwrap();
        let root = fs::canonicalize(path).unwrap();
        let before = root.join("original");
        let after = root.join("moved");
        let dir = before.join("子目录");
        fs::create_dir_all(&dir).unwrap();
        let file = dir.join("sample.tmp");
        fs::write(&file, b"keep").unwrap();
        let mut idx = Index::default();
        idx.dirs.push(Dir::new(
            dir.to_str().unwrap().trim_start_matches(r"\\?\").into(),
            0,
            false,
        ));
        idx.files.push(File::read(
            "sample.tmp".into(),
            0,
            &fs::metadata(&file).unwrap(),
        ));
        idx.allowed.push(OPTIONAL);
        fs::rename(&before, &after).unwrap();
        assert_eq!(remove(&idx, 0, OPTIONAL), 3);
        match std::os::windows::fs::symlink_dir(&after, &before) {
            Ok(()) => {
                assert_eq!(remove(&idx, 0, OPTIONAL), 3);
                assert_eq!(fs::read(&file).unwrap(), b"keep");
                fs::remove_dir(&before).unwrap();
            }
            Err(e) if e.raw_os_error() == Some(1314) => {} // No symlink privilege.
            Err(e) => panic!("{e}"),
        }
        fs::rename(after, &before).unwrap();
        assert_eq!(remove(&idx, 0, OPTIONAL), 0);
        fs::remove_dir(dir).unwrap();
        fs::remove_dir(before).unwrap();
        fs::remove_dir(root).unwrap();
    }

    #[test]
    fn only_snapshot_files() {
        let folder = std::env::temp_dir().join(format!(
            "CleanC-rust-{}-{}",
            std::process::id(),
            crate::rules::now()
        ));
        fs::create_dir(&folder).unwrap();
        let folder = fs::canonicalize(folder).unwrap();
        let mut idx = Index::default();
        idx.dirs.push(Dir::new(
            folder
                .display()
                .to_string()
                .trim_start_matches(r"\\?\")
                .into(),
            0,
            false,
        ));
        let p = folder.join("fixture.tmp");
        fs::write(&p, b"test").unwrap();
        idx.files.push(File::read(
            "fixture.tmp".into(),
            0,
            &fs::metadata(&p).unwrap(),
        ));
        idx.allowed.push(OPTIONAL);
        assert_ne!(remove(&idx, 1, OPTIONAL), 0);
        assert_ne!(remove(&idx, 0, 1), 0);
        let lock = fs::File::open(&p).unwrap();
        assert_eq!(remove(&idx, 0, OPTIONAL), 4);
        drop(lock);
        let link = folder.join("other.tmp");
        fs::hard_link(&p, &link).unwrap();
        assert_eq!(remove(&idx, 0, OPTIONAL), 8);
        fs::remove_file(link).unwrap();
        fs::write(&p, b"changed").unwrap();
        assert_eq!(remove(&idx, 0, OPTIONAL), 6);
        idx.files[0] = File::read("fixture.tmp".into(), 0, &fs::metadata(&p).unwrap());
        assert_eq!(remove(&idx, 0, OPTIONAL), 0);
        assert!(!p.exists());
        assert_ne!(remove(&idx, 0, OPTIONAL), 0);
        // A recreated file must survive replay of the previous snapshot.
        fs::write(&p, b"new").unwrap();
        assert_eq!(remove(&idx, 0, OPTIONAL), 6);
        assert_eq!(fs::read(&p).unwrap(), b"new");
        idx.files[0] = File::read("fixture.tmp".into(), 0, &fs::metadata(&p).unwrap());
        idx.allowed[0] = 0;
        idx.app_core = vec![true];
        assert_ne!(remove(&idx, 0, 4), 0);
        idx.app_core[0] = false;
        assert_eq!(remove(&idx, 0, 4), 0);
        fs::write(&p, b"manual").unwrap();
        idx.files[0] = File::read("fixture.tmp".into(), 0, &fs::metadata(&p).unwrap());
        idx.allowed[0] = crate::rules::MANUAL;
        assert_ne!(remove(&idx, 0, OPTIONAL), 0);
        assert_eq!(remove(&idx, 0, crate::rules::MANUAL), 0);
        assert!(!p.exists());
        fs::remove_dir(folder).unwrap();
    }

    // Real files only in a newly-created, isolated directory. No path from
    // a user's actual scan is ever passed to the deletion routine.
    #[test]
    fn repeat_cleanup() {
        let rounds = std::env::var("CLEANC_TEST_ROUNDS")
            .ok()
            .and_then(|n| n.parse::<usize>().ok())
            .unwrap_or(1)
            .clamp(1, 100);
        for round in 0..rounds {
            let path = std::env::temp_dir().join(format!(
                "CleanC-repeat-{}-{}-{round}",
                std::process::id(),
                crate::rules::now()
            ));
            fs::create_dir(&path).unwrap();
            let dir = fs::canonicalize(&path).unwrap();
            let root = dir
                .to_str()
                .unwrap()
                .trim_start_matches(r"\\?\")
                .to_string();
            assert!(root.starts_with("C:\\"));
            let snapshot = || {
                let mut s = Index::default();
                s.dirs.push(Dir::new(root.clone(), 0, false));
                for entry in fs::read_dir(&dir).unwrap() {
                    let e = entry.unwrap();
                    assert!(e.file_name().to_string_lossy().starts_with("sample-"));
                    let meta = e.metadata().unwrap();
                    assert!(meta.is_file());
                    s.files
                        .push(File::read(e.file_name().into_string().unwrap(), 0, &meta));
                    s.allowed.push(crate::rules::OPTIONAL);
                }
                s
            };
            for i in 0..256 {
                let name = format!("sample-{i}.{}", if i % 2 == 0 { "bin" } else { "tmp" });
                fs::write(dir.join(name), b"original").unwrap();
            }
            let s = snapshot();
            let lock = fs::File::open(dir.join("sample-0.bin")).unwrap();
            fs::write(dir.join("sample-1.tmp"), b"after scan").unwrap();
            for (id, file) in s.files.iter().enumerate() {
                let result = remove(&s, id, s.allowed[id]);
                let expected = match file.name.as_ref() {
                    "sample-0.bin" => 4,
                    "sample-1.tmp" => 6,
                    _ => 0,
                };
                assert_eq!(result, expected);
                assert_eq!(dir.join(&*file.name).exists(), result != 0);
            }
            drop(lock);
            let retry = snapshot();
            assert_eq!(retry.files.len(), 2);
            for (id, &level) in retry.allowed.iter().enumerate() {
                assert_eq!(remove(&retry, id, level), 0)
            }
            assert!(snapshot().files.is_empty());
            fs::remove_dir(&dir).unwrap();
        }
        println!(
            "PASS {rounds} rounds: {} verified deletions, {} expected first-pass skips, no false success",
            rounds * 256,
            rounds * 2
        );
    }
}
