//! Optional NTFS accelerator. The checkpoint contains directory listings, never
//! selection flags, cleanup levels, command lines or file contents.
use crate::index::{Dir, Listing, env_path, read};
use memmap2::Mmap;
use ntfs_reader::{JournalPosition, MftScan, Volume};
use std::{
    collections::{HashMap, HashSet},
    fs::{self, OpenOptions},
    io::{self, Write},
    ops::Range,
    os::windows::{fs::OpenOptionsExt, io::AsRawHandle},
    path::{Path, PathBuf},
};
use windows_sys::Win32::Storage::FileSystem::*;

const DEVICE: &str = r"\\.\C:";
const MAGIC: &[u8; 8] = b"CLCDB004";
const MAX_TIME: u64 = 2650467743999999999;
fn location(elevated: bool) -> Option<PathBuf> {
    let base = env_path("LOCALAPPDATA");
    if base.is_empty() {
        return None;
    }
    Some(
        PathBuf::from(base)
            .join("CleanC")
            .join(if elevated { "ntfs.idx" } else { "volume.idx" }),
    )
}

pub fn identity(path: &Path) -> Option<(u64, u32)> {
    let f = OpenOptions::new()
        .access_mode(FILE_READ_ATTRIBUTES)
        .custom_flags(FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT)
        .open(path)
        .ok()?;
    let mut info: BY_HANDLE_FILE_INFORMATION = unsafe { std::mem::zeroed() };
    if unsafe { GetFileInformationByHandle(f.as_raw_handle(), &mut info) } == 0
        || info.dwFileAttributes & 0x1410 != 0x10
    {
        return None;
    }
    Some((
        (u64::from(info.nFileIndexHigh) << 32) | u64::from(info.nFileIndexLow),
        info.dwVolumeSerialNumber,
    ))
}
fn valid(name: &str) -> bool {
    !name.is_empty()
        && !name.contains(['\\', '/', ':', '\0'])
        && !name.ends_with(['.', ' '])
        && name.len() <= 1020
}
fn number<const N: usize>(input: &mut &[u8]) -> Option<[u8; N]> {
    input.split_off(..N)?.try_into().ok()
}
pub fn append(
    dest: &mut Vec<u8>,
    name: &str,
    flags: u32,
    reference_or_size: u64,
    created: u64,
    modified: u64,
) {
    dest.extend((name.len() as u16).to_le_bytes());
    dest.extend(name.as_bytes());
    dest.extend(flags.to_le_bytes());
    dest.extend(reference_or_size.to_le_bytes());
    dest.extend(created.to_le_bytes());
    dest.extend(modified.to_le_bytes());
}
fn unpack(mut src: &[u8], dir: &Dir, id: usize) -> Option<Listing> {
    let mut list = Listing::default();
    while !src.is_empty() {
        let n = u16::from_le_bytes(number(&mut src)?) as usize;
        let name = std::str::from_utf8(src.split_off(..n)?).ok()?;
        let flags = u32::from_le_bytes(number(&mut src)?);
        let value = u64::from_le_bytes(number(&mut src)?);
        let created = u64::from_le_bytes(number(&mut src)?);
        let modified = u64::from_le_bytes(number(&mut src)?);
        if !valid(name)
            || modified > MAX_TIME
            || created > MAX_TIME
            || (flags & 16 == 0 && value > i64::MAX as u64)
        {
            return None;
        }
        list.add(dir, id, name, flags, value, (created, modified));
    }
    Some(list)
}

struct Saved {
    _lock: fs::File,
    map: Mmap,
    spans: HashMap<u64, Range<usize>>,
    cursor: JournalPosition,
}
impl Saved {
    fn open(path: &Path, serial: u32) -> Option<Self> {
        let file = OpenOptions::new()
            .read(true)
            .share_mode(FILE_SHARE_READ | FILE_SHARE_DELETE)
            .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT)
            .open(path)
            .ok()?;
        let len = file.metadata().ok()?.len();
        if !(60..=2_147_483_648).contains(&len) {
            return None;
        }
        // No writer may open this file while the mapping is being read.
        // Updates replace the entire file via a sibling, never in place.
        let map = unsafe { Mmap::map(&file) }.ok()?;
        let (body, digest) = map.split_at(map.len() - 32);
        if blake3::hash(body).as_bytes() != digest {
            return None;
        }
        let mut src = body;
        if &number(&mut src)? != MAGIC || u32::from_le_bytes(number(&mut src)?) != serial {
            return None;
        }
        let cursor = JournalPosition {
            journal_id: u64::from_le_bytes(number(&mut src)?),
            usn: i64::from_le_bytes(number(&mut src)?),
        };
        let mut spans = HashMap::new();
        while !src.is_empty() {
            let id = u64::from_le_bytes(number(&mut src)?);
            let len = u32::from_le_bytes(number(&mut src)?) as usize;
            let at = body.len() - src.len();
            src = src.get(len..)?;
            if id == 0 || spans.insert(id, at..at + len).is_some() {
                return None;
            }
        }
        Some(Self {
            _lock: file,
            map,
            spans,
            cursor,
        })
    }
}

use windows_sys::Win32::System::{IO::DeviceIoControl, Ioctl::*};
fn journal_root() -> Option<fs::File> {
    OpenOptions::new()
        .access_mode(0)
        .custom_flags(FILE_FLAG_BACKUP_SEMANTICS)
        .open(r"C:\")
        .ok()
}
fn journal() -> Option<(JournalPosition, i64)> {
    let f = journal_root()?;
    let mut bytes = [0u8; 80];
    let mut n = 0;
    // The directory handle supports the metadata-only journal API without elevation.
    if unsafe {
        DeviceIoControl(
            f.as_raw_handle(),
            FSCTL_QUERY_USN_JOURNAL,
            std::ptr::null(),
            0,
            bytes.as_mut_ptr().cast(),
            80,
            &mut n,
            std::ptr::null_mut(),
        )
    } == 0
        || n < 32
    {
        return None;
    }
    let mut buf = bytes.as_slice();
    let journal_id = u64::from_le_bytes(number(&mut buf)?);
    let first = i64::from_le_bytes(number(&mut buf)?);
    let usn = i64::from_le_bytes(number(&mut buf)?);
    let low = i64::from_le_bytes(number(&mut buf)?);
    Some((JournalPosition { journal_id, usn }, first.max(low)))
}
fn decode_changes(mut data: &[u8], dirty: &mut HashSet<u64>) -> Option<i64> {
    let next = i64::from_le_bytes(number(&mut data)?);
    while !data.is_empty() {
        let len = u32::from_le_bytes(data.get(..4)?.try_into().ok()?) as usize;
        if len < 60 || !len.is_multiple_of(8) {
            return None;
        }
        let row = data.split_off(..len)?;
        if row[4..6] != 2u16.to_le_bytes() {
            return None;
        }
        let reason = u32::from_le_bytes(row[40..44].try_into().ok()?);
        if reason & 0x10000 != 0 {
            return None;
        } // hard link change may affect multiple parents
        let child = u64::from_le_bytes(row[8..16].try_into().ok()?);
        let parent = u64::from_le_bytes(row[16..24].try_into().ok()?);
        dirty.insert(parent);
        if row[52] & 16 != 0 {
            dirty.insert(child);
        }
    }
    Some(next)
}
fn changed(
    from: JournalPosition,
    to: JournalPosition,
    tick: &impl Fn(usize) -> bool,
) -> Option<HashSet<u64>> {
    if from.journal_id != to.journal_id || from.usn > to.usn || from.usn < journal()?.1 {
        return None;
    }
    let f = journal_root()?;
    let mut dirty = HashSet::new();
    let mut data = vec![0u8; 262144];
    let mut request = READ_USN_JOURNAL_DATA_V1 {
        StartUsn: from.usn,
        ReasonMask: u32::MAX,
        ReturnOnlyOnClose: 0,
        Timeout: 0,
        BytesToWaitFor: 0,
        UsnJournalID: from.journal_id,
        MinMajorVersion: 2,
        MaxMajorVersion: 2,
    };
    while request.StartUsn < to.usn {
        if !tick(0) || dirty.len() > 32768 {
            return None;
        }
        let mut n = 0;
        // Synchronous request. Keep the two buffers alive until completion.
        if unsafe {
            DeviceIoControl(
                f.as_raw_handle(),
                FSCTL_READ_UNPRIVILEGED_USN_JOURNAL,
                (&raw const request).cast(),
                size_of_val(&request) as u32,
                data.as_mut_ptr().cast(),
                data.len() as u32,
                &mut n,
                std::ptr::null_mut(),
            )
        } == 0
        {
            return None;
        }
        let next = decode_changes(data.get(..n as usize)?, &mut dirty)?;
        if next <= request.StartUsn {
            return None;
        }
        request.StartUsn = next;
    }
    Some(dirty)
}

type Groups = HashMap<u64, Vec<u8>>;
fn cold(root: u64, tick: &impl Fn(usize) -> bool) -> Option<Groups> {
    let mut scan = MftScan::new(Volume::new(DEVICE).ok()?).ok()?;
    let mut groups = Groups::new();
    let mut count = 0;
    while let Some(chunk) = scan.next_chunk().ok()? {
        if !tick(count) {
            return None;
        }
        for item in chunk.files() {
            let Some(info) = item.standard_information() else {
                continue;
            };
            let mut attrs = info.file_attributes();
            let value = if item.is_directory() {
                attrs |= 16;
                groups.entry(item.reference()).or_default();
                item.reference()
            } else {
                count += 1;
                item.data_streams()
                    .find(|s| s.name.is_none())
                    .map_or(0, |s| s.size)
            };
            let stamp = |n: i128| (n / 100 + 116444736000000000).clamp(0, MAX_TIME as i128) as u64;
            let created = stamp(info.created().unix_timestamp_nanos());
            let modified = stamp(info.modified().unix_timestamp_nanos());
            for link in item.hard_links() {
                let Ok(name) = link.to_os_string().into_string() else {
                    continue;
                };
                if !valid(&name) {
                    continue;
                }
                let parent = link.parent_reference();
                append(
                    groups.entry(parent).or_default(),
                    &name,
                    attrs,
                    value,
                    created,
                    modified,
                );
            }
        }
    }
    if !groups.contains_key(&root) || scan.corrupt_records() != 0 {
        return None;
    }
    Some(groups)
}

#[derive(Default)]
pub struct Source {
    pub root: u64,
    elevated: bool,
    cursor: Option<JournalPosition>,
    disk: Option<Saved>,
    mft: Groups,
    dirty: HashSet<u64>,
    records: Vec<u8>,
}
impl Source {
    pub fn start(tick: &impl Fn(usize) -> bool) -> Option<Self> {
        if std::env::var_os("CLEANC_WALK_ONLY").is_some() || !tick(0) {
            return None;
        }
        let (root, serial) = identity(Path::new("C:\\"))?;
        let mut src = Self {
            root,
            ..Self::default()
        };
        let elevated = Volume::new(DEVICE).is_ok();
        src.elevated = elevated;
        let current = journal().map(|j| j.0);
        let serial = if elevated {
            serial ^ 0x80000000
        } else {
            serial
        };
        if let Some(now) = current
            && let Some(cache) = location(elevated).and_then(|path| Saved::open(&path, serial))
            && cache.spans.contains_key(&root)
            && let Some(dirty) = changed(cache.cursor, now, tick)
        {
            src.disk = Some(cache);
            src.dirty = dirty;
            src.cursor = Some(now);
        } else {
            if !tick(0) {
                return None;
            }
            if elevated {
                src.mft = cold(root, tick).unwrap_or_default();
            }
            if src.mft.is_empty() {
                src.cursor = current;
            } else if let Some(before) = current {
                let end = journal()?.0;
                src.dirty = changed(before, end, tick)?;
                src.cursor = Some(end);
            }
        }
        if let Some(cursor) = src.cursor {
            src.records.extend(MAGIC);
            src.records.extend(serial.to_le_bytes());
            src.records.extend(cursor.journal_id.to_le_bytes());
            src.records.extend(cursor.usn.to_le_bytes());
        }
        Some(src)
    }
    pub fn serial_walk(&self) -> bool {
        if self.disk.is_some() || !self.mft.is_empty() {
            return false;
        }
        let Ok(device) = OpenOptions::new().access_mode(0).open(DEVICE) else {
            return false;
        };
        let query = STORAGE_PROPERTY_QUERY {
            PropertyId: StorageDeviceSeekPenaltyProperty,
            QueryType: PropertyStandardQuery,
            AdditionalParameters: [0],
        };
        let mut out: DEVICE_SEEK_PENALTY_DESCRIPTOR = unsafe { std::mem::zeroed() };
        let mut n = 0;
        // Synchronous device property query. An unsupported hint leaves the parallel default.
        let ok = unsafe {
            DeviceIoControl(
                device.as_raw_handle(),
                IOCTL_STORAGE_QUERY_PROPERTY,
                (&raw const query).cast(),
                size_of_val(&query) as u32,
                (&raw mut out).cast(),
                size_of_val(&out) as u32,
                &mut n,
                std::ptr::null_mut(),
            )
        };
        ok != 0 && n >= 9 && out.IncursSeekPenalty != 0
    }
    pub fn method(&self) -> String {
        if self.disk.is_some() {
            format!("mmap + USN · {} 个变更目录", self.dirty.len())
        } else if !self.mft.is_empty() {
            "NTFS MFT".into()
        } else {
            "并行目录遍历".into()
        }
    }
    fn block(&self, key: u64) -> Option<&[u8]> {
        if key == 0 || self.dirty.contains(&key) {
            return None;
        }
        if let Some(saved) = &self.disk {
            return saved.map.get(saved.spans.get(&key)?.clone());
        }
        self.mft.get(&key).map(Vec::as_slice)
    }
    pub fn list(&self, dir: &Dir, id: usize) -> Listing {
        if let Some(bytes) = self.block(dir.reference)
            && let Some(list) = unpack(bytes, dir, id)
        {
            return list;
        }
        read(dir, id, self.cursor.is_some())
    }
    pub fn remember(&mut self, dir: &Dir, list: &Listing) {
        if self.cursor.is_none()
            || dir.reference == 0
            || list.issues.iter().any(|(_, why)| why != "链接或离线文件")
        {
            return;
        }
        let mut records = std::mem::take(&mut self.records);
        let raw = if let Some(new) = list.record.as_deref() {
            new
        } else if let Some(old) = self.block(dir.reference) {
            old
        } else {
            self.records = records;
            return;
        };
        let Ok(len) = u32::try_from(raw.len()) else {
            self.records = records;
            return;
        };
        // Copy only ordinary folders actually reached by CleanC's exclusion rules.
        records.extend(dir.reference.to_le_bytes());
        records.extend(len.to_le_bytes());
        records.extend(raw);
        self.records = records;
    }
    pub fn finish(self) -> io::Result<()> {
        if self.cursor.is_none() {
            return Ok(());
        }
        if let Some(path) = location(self.elevated) {
            save(&path, &self.records)?
        }
        Ok(())
    }
}
fn save(path: &Path, bytes: &[u8]) -> io::Result<()> {
    fs::create_dir_all(path.parent().unwrap())?;
    let tmp = path.with_extension(format!(
        "{}.{}.tmp",
        std::process::id(),
        crate::rules::now()
    ));
    let mut f = OpenOptions::new()
        .create_new(true)
        .write(true)
        .share_mode(0)
        .open(&tmp)?;
    let result = (|| {
        f.write_all(bytes)?;
        f.write_all(blake3::hash(bytes).as_bytes())?;
        f.sync_all()?;
        drop(f);
        fs::rename(&tmp, path)
    })();
    if result.is_err() {
        let _ = fs::remove_file(tmp);
    }
    result
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn malformed_records_are_rejected() {
        let root = Dir::new(r"C:\".into(), 0, false);
        for bad in [r"..", r"x\y", r"foo:bar", "test."] {
            let mut data = vec![];
            append(&mut data, bad, 0, 100, 0, 0);
            assert!(unpack(&data, &root, 0).is_none());
        }
        let mut raw = vec![];
        append(&mut raw, "sample.log", 0, 100, 1, 1);
        assert_eq!(unpack(&raw, &root, 0).unwrap().files[0].bytes, 100);
        assert!(unpack(&raw[..raw.len() - 1], &root, 0).is_none());
        let mut usn = vec![0u8; 72];
        usn[8] = 64;
        usn[12] = 2;
        usn[16] = 9;
        usn[24] = 7;
        usn[60] = 16;
        let mut dirty = HashSet::new();
        decode_changes(&usn, &mut dirty).unwrap();
        assert_eq!(dirty, HashSet::from([7, 9]));
        usn[8] = 0;
        assert!(decode_changes(&usn, &mut dirty).is_none());
    }
    #[test]
    fn mapping_rejects_truncation_and_wrong_drive() {
        let path = std::env::temp_dir().join(format!(
            "CleanCTest-{}-{}.idx",
            std::process::id(),
            crate::rules::now()
        ));
        let mut v = MAGIC.to_vec();
        v.extend(45u32.to_le_bytes());
        v.extend([0; 16]);
        v.extend(12u64.to_le_bytes());
        v.extend(0u32.to_le_bytes());
        save(&path, &v).unwrap();
        assert!(Saved::open(&path, 45).unwrap().spans.contains_key(&12));
        assert!(Saved::open(&path, 43).is_none());
        fs::write(&path, &v).unwrap();
        assert!(Saved::open(&path, 45).is_none());
        fs::remove_file(path).unwrap();
    }
}
