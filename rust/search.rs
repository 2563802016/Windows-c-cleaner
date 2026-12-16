use crate::{
    index::Index,
    query::{Query, Score, mask, readings},
};
use rayon::prelude::*;
use std::{
    cmp::Reverse,
    collections::HashMap,
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, Ordering},
    },
};

struct Refine {
    root: usize,
    text: String,
    ids: Arc<Vec<u32>>,
}

#[derive(Default)]
pub struct Catalog {
    // All file IDs precede directory IDs. Columns stay immutable until rescan.
    names: Vec<Arc<str>>,
    bits: Vec<u64>,
    spellings: HashMap<u32, Vec<String>>,
    pub(crate) keys: Vec<u32>,
    parents: Vec<u32>,
    times: Vec<i64>,
    sizes: Vec<u64>,
    last: Mutex<Option<Refine>>,
    visits: Mutex<HashMap<u32, u16>>,
}

impl Catalog {
    pub fn build(idx: &mut Index) -> Self {
        let mut pool = HashMap::<Arc<str>, u32>::new();
        let mut c = Self::default();
        let mut add = |name: &mut Arc<str>, parent: usize, stamp: u64, size: u64| {
            let key = if let Some((original, &key)) = pool.get_key_value(&**name) {
                *name = Arc::clone(original);
                key
            } else {
                let key = c.names.len() as u32;
                pool.insert(name.clone(), key);
                let lower = name.to_lowercase();
                let mut bits = mask(&lower);
                let py = readings(&lower);
                if !py.is_empty() {
                    for alias in &py {
                        bits |= mask(alias)
                    }
                    c.spellings.insert(key, py);
                }
                c.bits.push(bits);
                c.names.push(if **name == lower {
                    name.clone()
                } else {
                    lower.into()
                });
                key
            };
            c.keys.push(key);
            c.parents.push(parent as u32);
            c.times.push((stamp / 10000000) as i64 - 11644473600);
            c.sizes.push(size);
        };
        for file in &mut idx.files {
            add(&mut file.name, file.dir, file.modified, file.bytes)
        }
        for d in &idx.dirs {
            add(&mut Arc::from(d.leaf()), d.parent, d.modified, d.bytes)
        }
        c
    }
    fn score(&self, key: usize, q: &Query) -> Option<Score> {
        if self.bits[key] & q.required != q.required {
            return None;
        }
        let aliases = if self.names[key].is_ascii() {
            None
        } else {
            self.spellings.get(&(key as u32))
        };
        q.score(&self.names[key], aliases.map_or(&[], Vec::as_slice))
    }

    pub fn visit(&self, id: u32) {
        if (id as usize) < self.keys.len() {
            let mut visits = self.visits.lock().unwrap();
            let count = visits.entry(id).or_default();
            *count = count.saturating_add(1)
        }
    }

    fn precompute(&self, q: &Query) -> bool {
        if q.filters_only() {
            return false;
        }
        let step = (self.bits.len() / 2048).max(1);
        let mut sampled = self.bits.iter().step_by(step);
        let n = sampled.len();
        let passes = sampled
            .by_ref()
            .filter(|&&b| b & q.required == q.required)
            .count();
        q.narrowable() || passes * 2 < n
    }
}

impl Index {
    pub fn search(
        &self,
        root: usize,
        text: &str,
        sort: i32,
        similar: bool,
        cancel: &AtomicBool,
    ) -> Option<Vec<u32>> {
        let stopped = || cancel.load(Ordering::Relaxed);
        if root >= self.dirs.len() || stopped() {
            return None;
        }
        let c = &self.catalog;
        let text = text.trim();
        // Pasted absolute directories (including spaces) scope a search to
        // their exact subtree. Do not tokenize a directory as a filename.
        let raw = text
            .strip_prefix("file: ")
            .unwrap_or(text)
            .trim_matches('"');
        let mut root = root;
        let mut text = text;
        if raw.as_bytes().get(1) == Some(&b':') && raw.as_bytes().get(2) == Some(&b'\\') {
            let target = raw.trim_end_matches('\\').to_lowercase();
            if let Some(id) = self
                .dirs
                .iter()
                .position(|d| d.lower.trim_end_matches('\\') == target)
            {
                if root != 0 && !crate::index::under(&self.dirs[id].lower, &self.dirs[root].lower) {
                    return Some(vec![]);
                }
                root = id;
                text = "";
            }
        }
        let q = Query::parse(text);
        let mut scope = vec![false; self.dirs.len()];
        let mut paths = Vec::with_capacity(scope.len());
        for (i, d) in self.dirs.iter().enumerate() {
            if i % 2048 == 0 && stopped() {
                return None;
            }
            scope[i] = i == root || (i != 0 && scope[d.parent]);
            paths.push(if scope[i] {
                q.folder_score(&d.lower)
            } else {
                None
            });
        }
        let base = self.files.len();
        if text.is_empty() {
            let mut ids: Vec<u32> = self
                .order
                .iter()
                .filter(|&&id| scope[self.files[id].dir])
                .map(|&id| id as u32)
                .collect();
            if sort == 2 {
                ids.par_sort_unstable_by_key(|&id| (c.sizes[id as usize], id))
            }
            return (!stopped()).then_some(ids);
        }

        // Cache both exact and similar IDs, even if the UI currently hides similar hits.
        let prior = c
            .last
            .lock()
            .unwrap()
            .as_ref()
            .filter(|p| q.plain && root == p.root && text.starts_with(&p.text))
            .map(|p| p.ids.clone());
        let matches = if prior.is_none() && c.precompute(&q) {
            Some(
                (0..c.names.len())
                    .into_par_iter()
                    .with_min_len(512)
                    .map(|k| if stopped() { None } else { c.score(k, &q) })
                    .collect::<Vec<_>>(),
            )
        } else {
            None
        };
        if stopped() {
            return None;
        }
        let visits = c.visits.lock().unwrap().clone();
        let count = prior.as_ref().map_or(c.keys.len(), |p| p.len());
        let rank = |j: usize| {
            let id = prior.as_ref().map_or(j, |p| p[j] as usize);
            if id == base || id == base + root {
                return None;
            }
            let folder = paths[c.parents[id] as usize]?;
            let key = c.keys[id] as usize;
            let name = &c.names[key];
            let mut score = match &matches {
                Some(m) => m[key],
                None => c.score(key, &q),
            }?;
            if !q.accepts(name, id >= base, c.sizes[id], c.times[id]) {
                return None;
            }
            score.0 &= folder.0;
            if q.filters_only() {
                score.1 = c.times[id]
            } else if !visits.is_empty() {
                score.1 += i64::from(*visits.get(&(id as u32)).unwrap_or(&0)).min(10) * 30
            }
            Some((score, id as u32))
        };
        let order = |&(score, id): &(Score, u32)| {
            let i = id as usize;
            let primary = match sort {
                1 => -i128::from(c.sizes[i]),
                2 => i128::from(c.sizes[i]),
                _ => -i128::from(score.1),
            };
            let len = if sort == 0 {
                c.names[c.keys[i] as usize].len()
            } else {
                0
            };
            (Reverse(score.0), primary, len, id)
        };
        // Keep all blocks for CSV and totals. Sort locally, then merge the runs.
        let mut hits = (0..count.div_ceil(8192))
            .into_par_iter()
            .map(|chunk| {
                let mut batch = Vec::new();
                for j in chunk * 8192..count.min((chunk + 1) * 8192) {
                    if j % 256 == 0 && stopped() {
                        break;
                    }
                    if let Some(hit) = rank(j) {
                        batch.push(hit)
                    }
                }
                batch.sort_unstable_by_key(order);
                batch
            })
            .collect::<Vec<_>>()
            .into_iter()
            .flatten()
            .collect::<Vec<_>>();
        if stopped() {
            return None;
        }
        if q.narrowable() && hits.len() < c.keys.len() / 2 + 1 {
            *c.last.lock().unwrap() = Some(Refine {
                root,
                text: text.into(),
                ids: Arc::new(hits.iter().map(|x| x.1).collect()),
            });
        }
        if !similar && hits.iter().any(|(score, _)| score.0) {
            hits.retain(|(score, _)| score.0)
        }
        hits.par_sort_by_key(order);
        if stopped() {
            return None;
        }
        Some(hits.into_iter().map(|(_, id)| id).collect())
    }
}

// Rows represent software, groups or locations. Use the same parsed filters,
// retaining the software aliases and category labels already present in WPF.
pub fn rows(text: &str, data: &str, count: usize) -> Option<Vec<u32>> {
    let q = Query::parse(text);
    let mut fields = data.split_terminator('\0');
    let mut items = Vec::new();
    for _ in 0..count {
        items.push((
            fields.next()?,
            fields.next()?,
            fields.next()?,
            fields.next()?.parse::<i64>().ok()?,
            fields.next()?.parse::<i64>().ok()?,
            fields.next()? == "1",
        ));
    }
    if fields.next().is_some() {
        return None;
    }
    let mut hits: Vec<_> = items
        .par_iter()
        .enumerate()
        .filter_map(|(i, &(name, path, extra, size, modified, dir))| {
            let name = name.to_lowercase();
            let path = path.to_lowercase();
            if !q.accepts(&name, dir, size.max(0) as u64, modified) {
                return None;
            }
            let folder = q.folder_score(&path)?;
            let aliases = readings(&name);
            let direct = q.score(&name, &aliases);
            let mut score = if direct.is_some_and(|s| s.0) {
                direct?
            } else {
                let all = format!("{name} {path} {}", extra.to_lowercase());
                let mut s = q.score(&all, &aliases)?;
                s.1 -= 2000;
                direct.map_or(s, |d| d.max(s))
            };
            score.0 &= folder.0;
            if q.filters_only() {
                score.1 = modified
            }
            Some((score, i as u32))
        })
        .collect();
    if hits.iter().any(|(score, _)| score.0) {
        hits.retain(|(score, _)| score.0)
    }
    hits.sort_unstable_by_key(|&(score, i)| (Reverse(score), i));
    Some(hits.into_iter().map(|(_, id)| id).collect())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::index::{Dir, File};
    fn fixture() -> Index {
        let mut idx = Index::default();
        for leaf in [r"C:\", r"C:\Pictures", r"C:\logs"] {
            idx.dirs.push(Dir::new(leaf.into(), 0, false))
        }
        let mut add = |name: &str, dir, bytes| {
            idx.files.push(File {
                name: name.into(),
                dir,
                bytes,
                created: 0,
                modified: crate::rules::now(),
                flags: 0,
            });
        };
        add("report-cover.png", 1, 42);
        add("report.docx", 2, 550);
        add("银行流水.pdf", 2, 200);
        add("季度报告.xlsx", 2, 240);
        add("report.docx", 1, 300);
        add("rep-ort.txt", 2, 400);
        add("repart.txt", 2, 400);
        add("tmp.log", 2, 10);
        add("new file.exe", 1, 200);
        idx.catalog = Catalog::build(&mut idx);
        idx
    }
    fn find(idx: &Index, q: &str) -> Vec<u32> {
        idx.search(0, q, 0, false, &AtomicBool::new(false)).unwrap()
    }
    #[test]
    fn path_scope_aliases_and_filters() {
        let idx = fixture();
        assert!(Arc::ptr_eq(&idx.files[1].name, &idx.files[4].name));
        assert_eq!(find(&idx, "pict/report"), [4, 0]);
        assert_eq!(find(&idx, r"pict\report"), [4, 0]);
        assert_eq!(find(&idx, "*.log"), [7]);
        assert_eq!(find(&idx, "yinhang"), [2]);
        assert_eq!(find(&idx, "jdbg ext:xlsx"), [3]);
        assert_eq!(find(&idx, "type:image;video size:>41 dm:today"), [0]);
        assert_eq!(find(&idx, "file: report ext:docx size:301..600"), [1]);
        assert_eq!(find(&idx, "folder: logs"), [11]);
        assert_eq!(find(&idx, "\"new file\""), [8]);
        assert_eq!(find(&idx, "^report.docx$"), [1, 4]);
        assert!(find(&idx, "'rprt").is_empty());
        assert!(find(&idx, "rprt").contains(&1));
        assert_eq!(find(&idx, "report !cover"), [1, 4]);
        assert_eq!(
            idx.search(2, "report", 0, false, &AtomicBool::new(false))
                .unwrap(),
            [1]
        );
    }
    #[test]
    fn narrow_keeps_fuzzy_candidates_and_cancellation() {
        let idx = fixture();
        let go = AtomicBool::new(false);
        assert!(idx.search(0, "report", 0, true, &go).unwrap().len() > find(&idx, "report").len());
        for q in [
            "rep",
            "repo",
            "repor",
            "report",
            "report.docx",
            "repa",
            "repar",
            "repart",
            "rep",
        ] {
            assert_eq!(find(&idx, q), find(&fixture(), q), "{q}")
        }
        idx.catalog.visit(4);
        assert_eq!(find(&idx, "report")[0], 4);
        assert_eq!(idx.search(0, "report", 1, false, &go).unwrap(), [1, 4, 0]);
        go.store(true, Ordering::Relaxed);
        assert!(idx.search(0, "report", 0, false, &go).is_none());
    }
}
