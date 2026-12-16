//! Independent, MIT-licensed query language. All time ranges use local civil
//! boundaries and UTC seconds. No filesystem access in the matcher.
use chrono::{Datelike, Days, Local, NaiveDate};
use fuzzy_matcher::{FuzzyMatcher, skim::SkimMatcherV2};
use pinyin::ToPinyinMulti;
use regex::Regex;
use std::sync::LazyLock;
static FUZZY: LazyLock<SkimMatcherV2> =
    LazyLock::new(|| SkimMatcherV2::default().ignore_case().element_limit(32768));

#[derive(Default)]
pub struct Query {
    terms: Vec<String>,
    negative: Vec<String>,
    pub parent: String,
    ext: Vec<String>,
    types: Vec<String>,
    glob: Vec<Regex>,
    directory: Option<bool>,
    bytes: Option<(u64, u64)>,
    dates: Option<(i64, i64)>,
    pub required: u64,
    pub plain: bool,
    exact: bool,
    literal: bool,
}

fn size(s: &str) -> Option<u64> {
    let s = s.trim_end_matches('b').trim_end_matches('i');
    let (n, factor) = match s.as_bytes().last()? {
        b'k' => (&s[..s.len() - 1], 1024.),
        b'm' => (&s[..s.len() - 1], 1048576.),
        b'g' => (&s[..s.len() - 1], 1073741824.),
        b't' => (&s[..s.len() - 1], 1099511627776.),
        _ => (s, 1.),
    };
    let v = n.parse::<f64>().ok()? * factor;
    (v.is_finite() && v >= 0.).then_some(v as u64)
}
fn size_range(s: &str) -> Option<(u64, u64)> {
    if let Some((a, b)) = s.split_once("..") {
        return Some((size(a)?, size(b)?));
    }
    for (i, key) in [
        "empty", "tiny", "small", "medium", "large", "huge", "gigantic",
    ]
    .iter()
    .enumerate()
    {
        if s == *key {
            let limits = [
                0,
                1,
                16 << 10,
                1 << 20,
                128 << 20,
                1 << 30,
                4 << 30,
                u64::MAX,
            ];
            return Some((limits[i], limits[i + 1] - 1));
        }
    }
    let n = size(s.trim_start_matches(['>', '<', '=']))?;
    Some(if s.starts_with(">=") {
        (n, u64::MAX)
    } else if s.starts_with("<=") {
        (0, n)
    } else if s.starts_with('>') {
        (n.checked_add(1)?, u64::MAX)
    } else if s.starts_with('<') {
        (0, n.checked_sub(1)?)
    } else {
        (n, n)
    })
}

fn period(word: &str) -> Option<(i64, i64)> {
    let now = Local::now();
    let today = now.date_naive();
    let month = |y, m| NaiveDate::from_ymd_opt(y, m, 1);
    let midnight = |d: NaiveDate| {
        Some(
            d.and_hms_opt(0, 0, 0)?
                .and_local_timezone(Local)
                .earliest()?
                .timestamp(),
        )
    };
    let single = |d: NaiveDate| Some((midnight(d)?, midnight(d.succ_opt()?)?));
    let (y, m) = match word {
        "today" | "今天" => return single(today),
        "yesterday" | "昨天" => return single(today.pred_opt()?),
        "thisweek" | "本周" | "本週" => {
            let mon =
                today.checked_sub_days(Days::new(today.weekday().num_days_from_monday() as u64))?;
            return Some((
                midnight(mon)?,
                midnight(mon.checked_add_days(Days::new(7))?)?,
            ));
        }
        "thismonth" | "本月" => (today.year(), Some(today.month())),
        "thisyear" | "今年" => (today.year(), None),
        _ => {
            for (unit, n) in [('h', 3600), ('d', 86400), ('w', 604800)] {
                if let Some(k) = word.strip_suffix(unit) {
                    let delta = k.parse::<i64>().ok()?.checked_mul(n)?;
                    return (delta > 0)
                        .then_some((now.timestamp().checked_sub(delta)?, now.timestamp() + 1));
                }
            }
            if let Ok(d) = NaiveDate::parse_from_str(word, "%Y-%m-%d") {
                return single(d);
            }
            match word.split_once('-') {
                Some((y, m)) => (y.parse().ok()?, Some(m.parse().ok()?)),
                None => (word.parse().ok()?, None),
            }
        }
    };
    let start = month(y, m.unwrap_or(1))?;
    let end = match m {
        Some(m) if m < 12 => month(y, m + 1)?,
        _ => month(y.checked_add(1)?, 1)?,
    };
    Some((midnight(start)?, midnight(end)?))
}
fn dates(s: &str) -> Option<(i64, i64)> {
    if let Some((a, b)) = s.split_once("..") {
        return Some((period(a)?.0, period(b)?.1));
    }
    let (a, b) = period(s.trim_start_matches(['<', '>', '=']))?;
    Some(if s.starts_with(">=") {
        (a, i64::MAX)
    } else if s.starts_with("<=") {
        (i64::MIN, b)
    } else if s.starts_with('>') {
        (b, i64::MAX)
    } else if s.starts_with('<') {
        (i64::MIN, a)
    } else {
        (a, b)
    })
}

fn kind(name: &str, folder: bool) -> &'static str {
    if folder {
        return "folder";
    }
    match name.rsplit_once('.').map(|x| x.1).unwrap_or_default() {
        "png" | "jpg" | "jpeg" | "bmp" | "gif" | "tiff" | "webp" | "heic" | "svg" | "ico"
        | "avif" | "raw" => "image",
        "mp4" | "avi" | "mkv" | "mov" | "wmv" | "flv" | "webm" | "m4v" | "mpg" | "mpeg" | "ts" => {
            "video"
        }
        "mp3" | "aac" | "flac" | "wav" | "m4a" | "ogg" | "opus" | "wma" => "audio",
        "xls" | "xlsx" | "pdf" | "docx" | "doc" | "odt" | "txt" | "ppt" | "pptx" | "rtf" | "md"
        | "csv" | "epub" => "document",
        "zip" | "7z" | "gz" | "tar" | "rar" | "xz" | "bz2" | "zst" | "iso" => "archive",
        "rs" | "cpp" | "h" | "c" | "js" | "cs" | "css" | "html" | "py" | "java" | "json"
        | "xml" | "go" | "sh" | "ps1" | "toml" | "yml" | "yaml" => "code",
        "exe" | "msi" | "msix" | "appx" | "com" | "bat" | "cmd" => "app",
        _ => "other",
    }
}

pub fn mask(text: &str) -> u64 {
    text.bytes().fold(0, |bits, b| bits | (1u64 << (b % 64)))
}

// Keep a bounded set of full and abbreviated readings for polyphonic names.
pub fn readings(text: &str) -> Vec<String> {
    if text.is_ascii() {
        return vec![];
    }
    let mut forms = vec![(String::new(), String::new())];
    let mut han = false;
    for c in text.chars() {
        if let Some(multi) = c.to_pinyin_multi() {
            han = true;
            let mut next = Vec::new();
            for p in multi {
                for (full, short) in &forms {
                    let mut short = short.clone();
                    short.push(p.plain().as_bytes()[0] as char);
                    let x = (format!("{full}{}", p.plain()), short);
                    if !next.contains(&x) {
                        next.push(x)
                    }
                    if next.len() == 8 {
                        break;
                    }
                }
                if next.len() == 8 {
                    break;
                }
            }
            forms = next;
        } else {
            for (a, b) in &mut forms {
                a.push(c);
                b.push(c)
            }
        }
    }
    if !han {
        return vec![];
    }
    forms.into_iter().flat_map(|(a, b)| [a, b]).collect()
}

#[derive(Clone, Copy, Debug, Eq, PartialEq, Ord, PartialOrd)]
pub struct Score(pub bool, pub i64);

fn term(text: &str, part: &str, exact: bool) -> Option<Score> {
    let anchored = part.starts_with('^');
    let end = part.ends_with('$');
    let part = part.trim_start_matches('^').trim_end_matches('$');
    if anchored || end {
        if (anchored && !text.starts_with(part))
            || (end && !text.ends_with(part))
            || (anchored && end && text != part)
        {
            return None;
        }
        return Some(Score(true, 10000));
    }
    if let Some(pos) = text.find(part) {
        let bonus = if text == part {
            4000
        } else if pos == 0 {
            2000
        } else if !text.as_bytes()[pos - 1].is_ascii_alphanumeric() {
            800
        } else {
            0
        };
        return Some(Score(true, 10000 + bonus - (pos.min(500) as i64)));
    }
    if exact || (part.is_ascii() && part.len() < 3) {
        return None;
    }
    FUZZY.fuzzy_match(text, part).map(|s| Score(false, s))
}
impl Query {
    pub fn parse(raw: &str) -> Self {
        let text = raw.trim().to_lowercase();
        let mut q = Self {
            plain: text.chars().all(|c| c.is_alphanumeric() || c == ' '),
            ..Self::default()
        };
        let mut quoted = false;
        let mut tokens = Vec::new();
        let mut buf = String::new();
        for c in text.chars().chain([' ']) {
            if c == '"' {
                quoted = !quoted;
                q.exact = true
            } else if c.is_whitespace() && !quoted {
                if !buf.is_empty() {
                    tokens.push(std::mem::take(&mut buf))
                }
            } else {
                buf.push(c)
            }
        }
        if !buf.is_empty() {
            tokens.push(buf)
        }
        for part in tokens {
            let els = |s: &str| {
                s.split([';', ','])
                    .map(|e| e.trim_start_matches('.').to_owned())
                    .collect::<Vec<_>>()
            };
            match part.split_once(':') {
                Some(("literal", v)) if !v.is_empty() => {
                    q.literal = true;
                    q.exact = true;
                    q.terms.push(v.into());
                    continue;
                }
                Some(("ext", v)) if !v.is_empty() => {
                    q.ext.extend(els(v));
                    continue;
                }
                Some(("type", v)) if !v.is_empty() => {
                    q.types.extend(els(v));
                    continue;
                }
                Some(("size", v)) => {
                    if let Some(r) = size_range(v) {
                        q.bytes = Some(r);
                        continue;
                    }
                }
                Some(("dm", v)) => {
                    if let Some(r) = dates(v) {
                        q.dates = Some(r);
                        continue;
                    }
                }
                Some((k @ ("file" | "folder"), v)) => {
                    q.directory = Some(k == "folder");
                    if !v.is_empty() {
                        q.terms.push(v.into())
                    }
                    continue;
                }
                _ => {}
            }
            if let Some(v) = part.strip_prefix('!') {
                q.negative.push(v.into());
                continue;
            }
            let mut value = part.replace('/', "\\");
            if let Some((dir, name)) = value.rsplit_once('\\') {
                q.parent = dir.into();
                value = name.into();
            }
            if value.starts_with('\'') {
                q.exact = true;
                value.remove(0);
            }
            if let Some(ext) = value.strip_prefix("*.")
                && !ext.is_empty()
                && !ext.contains(['*', '?', '.'])
            {
                q.ext.push(ext.into());
                continue;
            }
            if value.contains(['?', '*']) {
                if value != "*.*" {
                    let pat = regex::escape(&value)
                        .replace("\\*", ".*")
                        .replace("\\?", ".");
                    if let Ok(re) = Regex::new(&format!("(?s)^{pat}$")) {
                        q.glob.push(re)
                    } else {
                        q.terms.push(value)
                    }
                }
            } else if !value.is_empty() {
                q.terms.push(value)
            }
        }
        q.required = q.terms.iter().fold(0, |m, t| {
            m | mask(t.trim_start_matches('^').trim_end_matches('$'))
        });
        q
    }
    pub fn narrowable(&self) -> bool {
        self.plain
            && !self.terms.is_empty()
            && self.terms.iter().all(|s| !s.is_ascii() || s.len() >= 3)
    }
    pub fn filters_only(&self) -> bool {
        self.terms.is_empty()
    }
    pub fn folder_score(&self, dir: &str) -> Option<Score> {
        if self.parent.is_empty() {
            Some(Score(true, 0))
        } else {
            term(dir, &self.parent, self.exact)
        }
    }
    pub fn accepts(&self, name: &str, dir: bool, size: u64, time: i64) -> bool {
        self.directory.is_none_or(|v| v == dir)
            && self
                .bytes
                .is_none_or(|(a, b)| !dir && (a..=b).contains(&size))
            && self
                .dates
                .is_none_or(|(a, b)| time != 0 && (a..b).contains(&time))
            && (self.types.is_empty() || self.types.iter().any(|t| t == kind(name, dir)))
            && (self.ext.is_empty()
                || (!dir
                    && name.rsplit_once('.').is_some_and(|(stem, e)| {
                        !stem.is_empty() && self.ext.iter().any(|x| x == e)
                    })))
            && self.glob.iter().all(|re| re.is_match(name))
    }
    pub fn score(&self, text: &str, aliases: &[String]) -> Option<Score> {
        if self.negative.iter().any(|w| text.contains(w)) {
            return None;
        }
        let mut result = Score(true, 0);
        for part in &self.terms {
            let direct = term(text, part, self.exact);
            let best = if self.literal || direct.is_some_and(|s| s.0) {
                direct
            } else {
                aliases
                    .iter()
                    .filter_map(|s| term(s, part, self.exact))
                    .map(|s| Score(s.0, s.1 - 1000))
                    .chain(direct)
                    .max()
            }?;
            result.0 &= best.0;
            result.1 += best.1;
        }
        Some(result)
    }
}
